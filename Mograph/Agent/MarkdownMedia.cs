using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Lattice.Controls;

namespace Mograph;

/// <summary>
/// The <see cref="MarkdownText.ImageFactory"/> of the assistant chat: math links become <see cref="MathView"/>s, local
/// images (rewritten by <see cref="ReplyMarkup"/>) are read from disk, and http(s) images are downloaded (bounded) and
/// cached. Images are shown at most <see cref="MaxWidth"/> wide; clicking one opens it in the default viewer.
/// </summary>
public static class MarkdownMedia
{
    /// <summary>Widest an image is drawn, in DIPs.</summary>
    public const double MaxWidth = 520;

    const long MaxBytes = 25 * 1024 * 1024;

    // Redirects are followed by hand so every hop is checked; connections go only to public addresses.
    static readonly HttpClient s_http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectCallback = ConnectPublicAsync,
    }) { Timeout = TimeSpan.FromSeconds(30) };
    static readonly ConcurrentDictionary<string, Task<Bitmap?>> s_cache = new();
    static readonly HashSet<string> s_imageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff" };

    static MarkdownMedia()
    {
        s_http.DefaultRequestHeaders.UserAgent.ParseAdd("Mograph/1.0");
    }

    /// <summary>Builds the control for one markdown image.</summary>
    public static Control? Build(MarkdownTextImageContext image)
    {
        var uri = image.Source;
        if (uri.Host.Equals(ReplyMarkup.Host, StringComparison.OrdinalIgnoreCase))
        {
            var seg = uri.AbsolutePath.Trim('/').Split('/');
            if (seg.Length != 2 || ReplyMarkup.Payload(seg[1]) is not { } payload) return null;
            return seg[0] switch
            {
                "math" => new MathView(payload, display: false),
                "math-display" => new MathView(payload, display: true),
                "file" => Picture(payload, image.AltText, LoadFile),
                _ => null,
            };
        }
        if (uri.Scheme is "http" or "https")
        {
            // A query string can carry data out of the conversation (a link planted by a page or file the model read):
            // such images load only when clicked.
            return uri.Query.Length > 1 ? ClickToLoad(uri, image.AltText) : Picture(uri.AbsoluteUri, image.AltText, LoadRemote);
        }
        return null;
    }

    static Control ClickToLoad(Uri uri, string alt)
    {
        var button = new Button
        {
            Content = $"Load image from {uri.Host}" + (alt.Length > 0 ? $" ({alt})" : ""),
            Margin = new Thickness(0, 4),
            Padding = new Thickness(8, 3),
        };
        ToolTip.SetTip(button, uri.AbsoluteUri);
        var host = new Border { Child = button };
        button.Click += (_, _) => host.Child = Picture(uri.AbsoluteUri, alt, LoadRemote);
        return host;
    }

    /// <summary>Connects only to public addresses: no loopback, private, link-local or multicast hosts.</summary>
    static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var addresses = await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token).ConfigureAwait(false);
        var target = addresses.FirstOrDefault(IsPublic) ?? throw new HttpRequestException($"{context.DnsEndPoint.Host} is not a public address.");
        var socket = new System.Net.Sockets.Socket(target.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new System.Net.IPEndPoint(target, context.DnsEndPoint.Port), token).ConfigureAwait(false);
            return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    static bool IsPublic(System.Net.IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (System.Net.IPAddress.IsLoopback(a) || a.Equals(System.Net.IPAddress.Any) || a.Equals(System.Net.IPAddress.IPv6Any)) return false;
        if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var b = a.GetAddressBytes();
            return !(b[0] == 10 || b[0] == 0 || b[0] >= 224
                     || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                     || (b[0] == 192 && b[1] == 168)
                     || (b[0] == 169 && b[1] == 254)
                     || (b[0] == 100 && b[1] >= 64 && b[1] <= 127));
        }
        return !(a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6Multicast || a.IsIPv6UniqueLocal);
    }

    static Control Picture(string key, string alt, Func<string, Task<Bitmap?>> load)
    {
        var status = new TextBlock { Text = "Loading image…", Opacity = 0.6, FontStyle = FontStyle.Italic, Margin = new Thickness(0, 4) };
        var host = new Border { Child = status, Margin = new Thickness(0, 4), Cursor = new Cursor(StandardCursorType.Hand) };
        if (alt.Length > 0) ToolTip.SetTip(host, alt);
        Avalonia.Automation.AutomationProperties.SetName(host, alt.Length > 0 ? alt : "Image");

        var task = s_cache.GetOrAdd(key, load);
        void Show(Task<Bitmap?> t)
        {
            if (t.IsCompletedSuccessfully && t.Result is { } bmp) host.Child = new FitImage(bmp, MaxWidth);
            else
            {
                s_cache.TryRemove(key, out _); // let a later render try again
                status.Text = $"[image not available: {(alt.Length > 0 ? alt : Path.GetFileName(key))}]";
            }
        }
        if (task.IsCompleted) Show(task);
        else task.ContinueWith(t => Dispatcher.UIThread.Post(() => Show(t)), TaskScheduler.Default);

        host.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || host.Child is not FitImage) return;
            var target = key.StartsWith('/') ? new Uri(key).AbsoluteUri : key;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
            catch { /* no viewer */ }
        };
        return host;
    }

    static Task<Bitmap?> LoadFile(string path) => Task.Run<Bitmap?>(() =>
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0 || info.Length > MaxBytes || !s_imageExtensions.Contains(info.Extension)) return null;
        using var stream = File.OpenRead(path);
        return new Bitmap(stream);
    });

    static async Task<Bitmap?> LoadRemote(string url)
    {
        var uri = new Uri(url);
        HttpResponseMessage? response = null;
        for (var hop = 0; ; hop++)
        {
            response?.Dispose();
            response = await s_http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not { } next) break;
            uri = next.IsAbsoluteUri ? next : new Uri(uri, next);
            if (hop >= 5 || uri.Scheme is not ("http" or "https")) { response.Dispose(); return null; }
        }
        using var _ = response;
        if (!response.IsSuccessStatusCode) return null;
        if (response.Content.Headers.ContentType?.MediaType is { } type && !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;
        if (response.Content.Headers.ContentLength > MaxBytes) return null;
        await using var src = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = await src.ReadAsync(chunk).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > MaxBytes) return null;
        }
        buffer.Position = 0;
        return new Bitmap(buffer);
    }
}
