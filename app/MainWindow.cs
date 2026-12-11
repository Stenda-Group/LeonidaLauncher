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
        _bridge.PickFolder = (start, title) => (string?)Invoke(() =>
        {
            using var d = new FolderBrowserDialog { UseDescriptionForTitle = true, SelectedPath = start, Description = title };
            return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null;
        });
        _bridge.Recycle = path => (bool)Invoke(() => Files.Recycle(path, Handle));
        _bridge.PickFiles = title => (string[]?)Invoke(() =>
        {
            using var d = new OpenFileDialog { Title = title, Multiselect = true, Filter = "Mods (*.dll;*.asi)|*.dll;*.asi" };
            return d.ShowDialog(this) == DialogResult.OK ? d.FileNames : null;
        });
        Resize += (_, _) =>
        {
            Padding = new Padding(0, WindowState == FormWindowState.Normal ? Grip : 0, 0, 0);
            PostWindow();
        };
        Padding = new Padding(0, Grip, 0, 0);
        Load += async (_, _) => await Start();
    }

    static WebView2 NewView() => new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Background };

    // The window has no Windows title bar: the page draws its own (drag area and the three buttons). The side and
    // bottom borders stay Windows' own, so resizing, the shadow and snapping work as usual; a thin strip above the page
    // resizes from the top.
    const int Grip = 4;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x83 /* WM_NCCALCSIZE */ && m.WParam != IntPtr.Zero)
        {
            int top = Marshal.ReadInt32(m.LParam, 4);
            base.WndProc(ref m);
            // Maximised, Windows pushes the frame off the screen: the page must not follow it there.
            Marshal.WriteInt32(m.LParam, 4, top + (IsZoomed(Handle) ? GetSystemMetrics(33) + GetSystemMetrics(92) : 0));
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == 0x84 /* WM_NCHITTEST */ && (int)m.Result == 1 /* HTCLIENT */ && WindowState == FormWindowState.Normal)
        {
            long at = m.LParam.ToInt64();
            var p = PointToClient(new Point((short)(at & 0xFFFF), (short)((at >> 16) & 0xFFFF)));
            if (p.Y < Grip) m.Result = p.X < 12 ? 13 /* HTTOPLEFT */ : p.X > ClientSize.Width - 12 ? 14 /* HTTOPRIGHT */ : 12 /* HTTOP */;
        }
    }

    void PostWindow() =>
        _view.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { @event = "window", maximized = WindowState == FormWindowState.Maximized }));

    [DllImport("user32.dll")]
    static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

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
        // The page's own title bar moves the window (CSS app-region).
        // shortcut: a WebView2 runtime older than 123 refuses this and the window cannot be dragged, update the runtime.
        try { cw.Settings.IsNonClientRegionSupportEnabled = true; } catch (NotImplementedException) { }
        cw.NavigationCompleted += (_, _) => PostWindow();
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
        if (action == "window")
        {
            string what = m["do"]?.GetValue<string>() ?? "";
            if (what == "close") { Close(); return; }
            WindowState = what == "minimize" ? FormWindowState.Minimized
                : WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            _view.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { rid, ok = true }));
            return;
        }
        try
        {
            object? data = await Task.Run(() => _bridge.Handle(action, m));
            if (action == "play") WindowState = FormWindowState.Minimized;  // out of the game's way
            json = JsonSerializer.Serialize(new { rid, ok = true, data }, Camel);
        }
        catch (AppError ex) { json = JsonSerializer.Serialize(new { rid, ok = false, code = ex.Code, detail = ex.Detail }); }
        catch (Exception ex) { json = JsonSerializer.Serialize(new { rid, ok = false, code = "unexpected", detail = ex.Message }); }
        _view.CoreWebView2?.PostWebMessageAsJson(json);
    }
}
