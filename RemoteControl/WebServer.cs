using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace RemoteControl;

/// <summary>提供網頁、登入驗證與 WebSocket 連線。同時只保留一個遠端連線。</summary>
sealed class WebServer(Settings settings, Func<string> getClipboard, Action<string> setClipboard)
{
    // WebSocket 關閉代碼;4001 在 app.js 也會用到
    const int ClosedByNewConnection = 4001, ClosedByHost = 4003;
    const string CookieName = "remote_session";
    const int MaxFailures = 5;
    static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(5);

    readonly ConcurrentDictionary<string, bool> _tokens = new();
    readonly Dictionary<string, (int Count, DateTime Last)> _failures = [];
    WebApplication? _app;
    RemoteSession? _session;

    /// <summary>連線者改變時觸發,參數是 IP;null 表示沒有人連線。</summary>
    public event Action<string?>? ClientChanged;

    public async Task StartAsync()
    {
        var certificate = Settings.LoadCertificate(GetLanAddresses());
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 4096;
            options.Listen(IPAddress.Any, settings.Port, listen => listen.UseHttps(certificate));
        });

        var app = builder.Build();
        app.Use(CheckRequestAsync);
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(5),
            KeepAliveTimeout = TimeSpan.FromSeconds(10),
        });
        app.MapGet("/", () => Page("index.html", "text/html; charset=utf-8"));
        app.MapGet("/app.js", () => Page("app.js", "text/javascript; charset=utf-8"));
        app.MapGet("/style.css", () => Page("style.css", "text/css; charset=utf-8"));
        app.MapGet("/icon.png", () => Page("icon.png", "image/png"));
        app.MapGet("/session", (HttpContext c) => IsLoggedIn(c) ? Results.Ok() : Results.Unauthorized());
        app.MapPost("/login", Login);
        app.MapPost("/logout", (HttpContext c) => { _tokens.TryRemove(c.Request.Cookies[CookieName] ?? "", out _); });
        app.Map("/ws", HandleSocketAsync);

        try { await app.StartAsync(); }
        catch { await app.DisposeAsync(); throw; }
        _app = app;
    }

    public async Task StopAsync()
    {
        if (_app == null) return;
        await DisconnectAsync();
        using var timeout = new CancellationTokenSource(3000);
        await _app.StopAsync(timeout.Token);
        await _app.DisposeAsync();
        _app = null;
    }

    /// <summary>中斷目前連線,並讓所有已登入的瀏覽器必須重新輸入密碼。</summary>
    public async Task DisconnectAsync()
    {
        _tokens.Clear();
        if (_session is { } session) await session.CloseAsync(ClosedByHost);
    }

    static async Task CheckRequestAsync(HttpContext context, RequestDelegate next)
    {
        if (!IsPrivate(context.Connection.RemoteIpAddress!))
        {
            context.Response.StatusCode = 403;
            return;
        }
        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers.XFrameOptions = "DENY";
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'self'; connect-src 'self' wss:; img-src 'self' blob: data:";
        await next(context);
    }

    static IResult Page(string name, string contentType) =>
        Results.Stream(typeof(WebServer).Assembly.GetManifestResourceStream(name)!, contentType);

    bool IsLoggedIn(HttpContext context) =>
        context.Request.Cookies[CookieName] is { } token && _tokens.ContainsKey(token);

    record LoginRequest(string Password);

    IResult Login(LoginRequest request, HttpContext context)
    {
        string ip = context.Connection.RemoteIpAddress!.ToString();
        lock (_failures)
        {
            var (count, last) = _failures.GetValueOrDefault(ip);
            if (DateTime.UtcNow - last > LockDuration) count = 0;
            if (count >= MaxFailures) return Results.StatusCode(429);
            if (!settings.CheckPassword(request.Password))
            {
                _failures[ip] = (count + 1, DateTime.UtcNow);
                return Results.Unauthorized();
            }
            _failures.Remove(ip);
        }

        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _tokens[token] = true;
        context.Response.Cookies.Append(CookieName, token,
            new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict });
        return Results.Ok();
    }

    async Task HandleSocketAsync(HttpContext context)
    {
        bool sameOrigin = Uri.TryCreate(context.Request.Headers.Origin, UriKind.Absolute, out var origin)
            && origin.Authority.Equals(context.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
        if (!context.WebSockets.IsWebSocketRequest || !sameOrigin || !IsLoggedIn(context))
        {
            context.Response.StatusCode = 401;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var session = new RemoteSession(socket, getClipboard, setClipboard);
        if (Interlocked.Exchange(ref _session, session) is { } old) await old.CloseAsync(ClosedByNewConnection);
        ClientChanged?.Invoke(context.Connection.RemoteIpAddress!.ToString());
        try { await session.RunAsync(); }
        finally
        {
            if (Interlocked.CompareExchange(ref _session, null, session) == session) ClientChanged?.Invoke(null);
        }
    }

    static bool IsPrivate(IPAddress address)
    {
        byte[] b = address.MapToIPv4().GetAddressBytes();
        return b[0] is 10 or 127
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>本機的區網 IPv4 位址,有預設閘道的網路卡排在前面。</summary>
    public static List<IPAddress> GetLanAddresses() =>
        [.. NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => n.GetIPProperties())
            .OrderByDescending(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .SelectMany(p => p.UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a))];
}
