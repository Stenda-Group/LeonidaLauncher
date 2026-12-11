using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LeonidaLauncher;

// The only window: a WebView2 showing the interface (wwwroot, embedded in the exe) and passing its requests to the
// Bridge. Messages go in pairs: { rid, action, ... } from the page, { rid, ok, data | code, detail } back.
sealed class MainWindow : Form
{
    // Records (offers, saves, options) reach the page with the same lower-case names as the rest.
    static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    static readonly Color Background = Color.FromArgb(11, 8, 22);
    static readonly Assembly Self = typeof(MainWindow).Assembly;

    // MSBuild may write sub-folders with "\" in resource names: index them by "/" path.
    static readonly Dictionary<string, string> Resources = Self.GetManifestResourceNames()
        .Where(n => n.StartsWith("www/") || n.StartsWith("www\\"))
        .ToDictionary(n => n[4..].Replace('\\', '/'), n => n, StringComparer.OrdinalIgnoreCase);

    WebView2 _view = NewView();
    int _revivals;
    readonly Bridge _bridge = new();

    public MainWindow()
    {
        Text = "Leonida Launcher";
        BackColor = Background;
        MinimumSize = new Size(1120, 720);
        Size = new Size(1320, 840);
        StartPosition = FormStartPosition.CenterScreen;
        using (var icon = Open("img/icon.ico")) if (icon != null) Icon = new Icon(icon);
        Controls.Add(_view);
        _bridge.PickFolder = start => (string?)Invoke(() =>
        {
            using var d = new FolderBrowserDialog { UseDescriptionForTitle = true, SelectedPath = start, Description = "Leonida Launcher" };
            return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null;
        });
        Load += async (_, _) => await Start();
    }

    static WebView2 NewView() => new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Background };

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int yes = 1;
        DwmSetWindowAttribute(Handle, 20, ref yes, sizeof(int));  // dark title bar
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    static Stream? Open(string path) =>
        Resources.TryGetValue(path.Replace('\\', '/').TrimStart('/'), out var name) ? Self.GetManifestResourceStream(name) : null;

    static string Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".ico" => "image/x-icon",
        _ => "application/octet-stream",
    };

    async Task Start()
    {
        try
        {
            var data = Path.Combine(AppSettings.AppFolder, "WebView2");
            await _view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, data));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Microsoft Edge WebView2 Runtime: https://go.microsoft.com/fwlink/p/?LinkId=2124703\n\n" + ex.Message,
                "Leonida Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }
        var view = _view;
        var cw = view.CoreWebView2;
        cw.ProcessFailed += (_, e) => BeginInvoke(() => { if (view == _view) Revive(e.ProcessFailedKind); });
        cw.AddWebResourceRequestedFilter("https://leonida.launcher/*", CoreWebView2WebResourceContext.All);
        cw.WebResourceRequested += (_, e) =>
        {
            string path = Uri.UnescapeDataString(new Uri(e.Request.Uri).AbsolutePath.TrimStart('/'));
            if (path.Length == 0) path = "index.html";
            var stream = Open(path);
            e.Response = stream == null
                ? cw.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                : cw.Environment.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {Mime(path)}\r\nCache-Control: no-store");
        };
        cw.Settings.AreDefaultContextMenusEnabled = false;
        cw.Settings.IsStatusBarEnabled = false;
        cw.Settings.IsZoomControlEnabled = false;
#if !DEBUG
        cw.Settings.AreDevToolsEnabled = false;
        cw.Settings.AreBrowserAcceleratorKeysEnabled = false;
#endif
        cw.WebMessageReceived += Receive;
        cw.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://leonida.launcher/")) e.Cancel = true; };
        cw.NewWindowRequested += (_, e) => e.Handled = true;
        cw.Navigate("https://leonida.launcher/index.html");
    }

    // The browser behind the page can die: an overlay hooked into it (RivaTuner) crashes it at start now and then,
    // and the window stayed empty. A new one takes its place; the page reloads and reads the launcher's state again.
    // shortcut: after three revivals the window is left empty, show a message there if it ever happens.
    async void Revive(CoreWebView2ProcessFailedKind kind)
    {
        if (kind == CoreWebView2ProcessFailedKind.RenderProcessExited) { _view.CoreWebView2.Reload(); return; }
        if (kind != CoreWebView2ProcessFailedKind.BrowserProcessExited || ++_revivals > 3) return;
        Controls.Remove(_view);
        _view.Dispose();
        Controls.Add(_view = NewView());
        await Start();
    }

    async void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonObject? m;
        try { m = JsonNode.Parse(e.WebMessageAsJson) as JsonObject; } catch (JsonException) { return; }
        if (m == null) return;
        long rid = m["rid"]?.GetValue<long>() ?? 0;
        string action = m["action"]?.GetValue<string>() ?? "";
        string json;
        try
        {
            object? data = await Task.Run(() => _bridge.Handle(action, m));
            json = JsonSerializer.Serialize(new { rid, ok = true, data }, Camel);
        }
        catch (AppError ex) { json = JsonSerializer.Serialize(new { rid, ok = false, code = ex.Code, detail = ex.Detail }); }
        catch (Exception ex) { json = JsonSerializer.Serialize(new { rid, ok = false, code = "unexpected", detail = ex.Message }); }
        _view.CoreWebView2?.PostWebMessageAsJson(json);
    }
}
