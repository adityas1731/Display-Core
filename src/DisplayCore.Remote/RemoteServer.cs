using System.Net;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using DisplayCore.Application.Diagnostics;

namespace DisplayCore.Remote;

public interface IRemoteListener
{
    bool Running { get; }
    string? Address { get; }
    IReadOnlyList<RemoteRequestObservation> RecentRequests => [];
    void ConfigureHostname(string? hostname) { }
    void DenyNewRequests();
    Task StartAsync(RemoteLanInterface network, int port, CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
}

public sealed partial class RemoteServer(RemoteAuthority authority, IRemoteProfileFacade profiles,
    ILogger<RemoteServer>? logger = null, TimeProvider? time = null,
    Func<string>? accentColor = null) : IAsyncDisposable, IRemoteListener
{
    // A new name prevents an old HTTPS Secure cookie from blocking HTTP cookie issuance.
    // Legacy credentials are revoked at the transport cutover and never read here.
    public const string CookieName = "dc_remote_lan";
    private readonly ILogger _logger = FailureIsolatedLogger.Wrap(logger);
    private readonly RemoteRateLimits _limits = new(time);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly RemoteConnectionDiagnostics _requests = new(time);
    public IReadOnlyList<RemoteRequestObservation> RecentRequests => _requests.Recent;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private WebApplication? _app;
    private CancellationTokenSource? _lifetime;
    private volatile bool _accepting;
    private int _generation;
    private int _activeGeneration;
    private RemoteLanInterface? _network;
    private string? _origin;
    private string? _hostname;
    private CancellationToken _hostStopping;
    public bool Running => _accepting && Volatile.Read(ref _activeGeneration) == Volatile.Read(ref _generation)
        // Kestrel's host can stop independently of a desktop Configure/Stop call.
        // A stale admission flag must not suppress the controller's recovery path.
        // Keep the token rather than reading services on a concurrently disposed app.
        && !_hostStopping.IsCancellationRequested;
    public string? Address => Running ? _origin : null;
    public void ConfigureHostname(string? hostname)
    {
        if (hostname is not null && RemoteHostname.Ordinal(authority.Preferences.ServerId, hostname) == 0)
            throw new ArgumentException("Invalid local hostname identity.");
        Volatile.Write(ref _hostname, hostname);
    }
    public void DenyNewRequests() { Interlocked.Increment(ref _generation); _accepting = false; }
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { MaxDepth = 4, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private sealed class PairRequest
    {
        public string? Token { get; init; }
        public string? Code { get; init; }
        public string? Name { get; init; }
    }
    private sealed class ClaimRequest { public string? Receipt { get; init; } }

    internal void ConfigureTestTransport(RemoteLanInterface network, int port)
    {
        if (!network.IsEligible || !authority.Preferences.Enabled) throw new InvalidOperationException();
        _network = network; _origin = $"http://{network.Address}:{port}";
        _activeGeneration = Volatile.Read(ref _generation); _accepting = true;
    }

    public async Task StartAsync(RemoteLanInterface network, int port, CancellationToken ct = default)
    {
        if (!network.IsEligible || !authority.Preferences.Enabled || port is < 1024 or > 65535)
            throw new InvalidOperationException("Remote Control requires an explicitly selected private physical LAN interface.");
        await _lifecycle.WaitAsync(ct);
        try
        {
            var generation = Volatile.Read(ref _generation);
            if (_app is not null) throw new InvalidOperationException("Remote server is already running.");
            _logger.LogInformation("REMOTE bind_starting address={Address} port={Port}", network.Address, port);
            if (RemoteStartupFailure.PortInUse(network.Address, port)) throw RemoteStartupFailure.Create("PortInUse", port).Exception();
            // No default configuration providers/environment URLs, request logging, forwarded headers or CORS.
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
            { ApplicationName = typeof(RemoteServer).Assembly.FullName, Args = [] });
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxRequestBodySize = 4096;
                options.Limits.MaxConcurrentConnections = 32;
                options.Limits.MaxRequestHeadersTotalSize = 8192;
                options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
                // Safari can reuse HTTP/1 connections for ~29 seconds idle. Close later, not inside that window.
                // This is idle reuse only: retain the separate short header timeout and all resource caps.
                options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(60);
                options.Listen(network.Address, port, listen =>
                {
                    listen.Protocols = HttpProtocols.Http1;
                });
            });
            var app = builder.Build();
            app.UseWebSockets();
            _network = network;
            _origin = $"http://{network.Address}:{port}";
            _lifetime = new();
            app.Run(HandleAsync);
            try { await app.StartAsync(ct); }
            catch { await app.DisposeAsync(); _lifetime.Dispose(); _lifetime = null; throw; }
            _app = app;
            _hostStopping = app.Lifetime.ApplicationStopping;
            _requests.Reset();
            Volatile.Write(ref _activeGeneration, generation); _accepting = true;
            _logger.LogInformation("REMOTE server_started address={Address} interface={InterfaceId}", _origin, network.Id);
            _logger.LogInformation("REMOTE bind_succeeded address={Address} port={Port}", network.Address, port);
        }
        catch (Exception exception)
        {
            var failure = RemoteStartupFailure.From(exception, port);
            _logger.LogError("REMOTE bind_failed reason={Reason} address={Address} port={Port} type={ErrorType}",
                failure.Reason, network.Address, port, exception.GetType().Name);
            throw failure.Exception(exception);
        }
        finally { _lifecycle.Release(); }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        DenyNewRequests(); // Deny new requests even while Kestrel is draining existing requests.
        await _lifecycle.WaitAsync(ct);
        try
        {
            await authority.CancelPairingAsync(ct);
            if (_app is not { } app) return;
            _app = null;
            _lifetime?.Cancel();
            try { await app.StopAsync(ct); }
            finally
            {
                await app.DisposeAsync();
                _lifetime?.Dispose(); _lifetime = null;
                _logger.LogInformation("REMOTE server_stopped");
            }
        }
        finally { _lifecycle.Release(); }
    }
    public async ValueTask DisposeAsync() { await StopAsync(); }

    // The same handler is exercised with synthetic HttpContexts in security tests, without opening a LAN port.
    public async Task HandleAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        var generation = Volatile.Read(ref _generation);
        var observe = false;
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = RemoteWebAssets.ContentSecurityPolicy;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers.CacheControl = "no-store";
        try
        {
            if (!Running || _network is null || _origin is null) { await Error(context, 503, "offline"); return; }
            var requestOrigin = "http://" + context.Request.Host.Value;
            var stableOrigin = Volatile.Read(ref _hostname) is { } hostname
                ? $"http://{hostname}:{new Uri(_origin).Port}" : null;
            if (!_network.Contains(context.Connection.RemoteIpAddress)
                || !(string.Equals(requestOrigin, _origin, StringComparison.Ordinal)
                    || string.Equals(requestOrigin, stableOrigin, StringComparison.OrdinalIgnoreCase))
                || context.Request.Scheme != "http") { await Error(context, 403, "network_denied"); return; }
            observe = !IPAddress.IsLoopback(context.Connection.RemoteIpAddress!)
                && !context.Connection.RemoteIpAddress!.Equals(_network.Address);
            // Explicitly permit only this validated origin's socket; avoid relying
            // on browser-specific 'self' matching between http: and ws: schemes.
            headers.ContentSecurityPolicy = headers.ContentSecurityPolicy.ToString().Replace(
                "connect-src 'self';", $"connect-src 'self' ws://{context.Request.Host.Value};", StringComparison.Ordinal);
            var peer = context.Connection.RemoteIpAddress!.ToString();
            if (!_limits.Allow("requests:" + peer, 180, TimeSpan.FromMinutes(1), out var requestRetryAfter))
            { SetRetryAfter(context, requestRetryAfter); await Error(context, 429, "rate_limited"); return; }
            var path = context.Request.Path.Value;
            var post = HttpMethods.IsPost(context.Request.Method);
            // A diagnostic-IP origin cannot submit into the hostname origin (or vice versa).
            if (post && !string.Equals(context.Request.Headers.Origin.ToString(), requestOrigin, StringComparison.OrdinalIgnoreCase))
            { await Error(context, 403, "origin_denied"); return; }
            if (HttpMethods.IsGet(context.Request.Method) && path == "/api/v1/pair/echo")
            {
                if (!context.WebSockets.IsWebSocketRequest || context.Request.QueryString.HasValue
                    || !string.Equals(context.Request.Headers.Origin.ToString(), requestOrigin, StringComparison.OrdinalIgnoreCase))
                { await Error(context, 403, "origin_denied"); return; }
                await HandleTouchEchoAsync(context); return;
            }
            if (HttpMethods.IsGet(context.Request.Method) && path is "/" or "/pair" or "/app.js" or "/app.css" or "/touch-echo.js")
            {
                await Asset(context, path); return;
            }
            if (HttpMethods.IsGet(context.Request.Method) && path == "/api/v1/public/info")
            {
                await context.Response.WriteAsJsonAsync(new { authority.Preferences.ServerId,
                    Name = Environment.MachineName, AccentColor = ReadAccentColor() }); return;
            }
            if (post && path == "/api/v1/pair")
            {
                if (!_limits.Allow("pairing:global", 5, TimeSpan.FromMinutes(1), out var pairingRetryAfter))
                { SetRetryAfter(context, pairingRetryAfter); await Error(context, 429, "pairing_locked"); return; }
                var payload = await ReadJson<PairRequest>(context);
                if (payload is null)
                { _logger.LogWarning("REMOTE pairing_failed reason=invalid_payload"); await Error(context, 400, "invalid_request"); return; }
                // Every browser must submit the PC's code; token-only QR pairing is not supported.
                if (payload.Token is not null || payload.Code is not { Length: 6 })
                { await Error(context, 401, "pairing_denied"); return; }
                var receipt = await authority.PairAsync(null, payload.Code, payload.Name,
                    context.Request.Headers.UserAgent.ToString(), context.RequestAborted);
                if (receipt is null) { await Error(context, 401, "pairing_denied"); return; }
                context.Response.StatusCode = 202;
                await context.Response.WriteAsJsonAsync(new { receipt.Receipt, receipt.ExpiresAt, Interaction = "touch-echo" }); return;
            }
            if (post && path == "/api/v1/pair/claim")
            {
                var payload = await ReadJson<ClaimRequest>(context);
                if (payload?.Receipt is not { Length: 43 } receipt) { await Error(context, 400, "invalid_request"); return; }
                var paired = await authority.ClaimPairingAsync(receipt, context.RequestAborted);
                if (paired is null)
                {
                    if (authority.IsPairingPending(receipt))
                    { context.Response.StatusCode = 202; await context.Response.WriteAsJsonAsync(new { Status = "pending" }); return; }
                    await Error(context, 401, "pairing_denied"); return;
                }
                context.Response.Cookies.Append(CookieName, paired.Cookie, new CookieOptions
                { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/api/v1", Secure = false,
                    Expires = paired.Device.ExpiresAt, IsEssential = true });
                await context.Response.WriteAsJsonAsync(new { authority.Preferences.ServerId }); return;
            }
            var isRead = HttpMethods.IsGet(context.Request.Method) && path is "/api/v1/me" or "/api/v1/state" or "/api/v1/profiles";
            var isApply = post && path is not null && path.StartsWith("/api/v1/profiles/", StringComparison.Ordinal)
                && path.EndsWith("/apply", StringComparison.Ordinal);
            var isLogout = post && path == "/api/v1/logout";
            if (!isRead && !isApply && !isLogout) { await Error(context, 404, "not_found"); return; }
            var cookie = context.Request.Cookies[CookieName];
            var device = await authority.AuthenticateAsync(cookie, context.RequestAborted);
            if (device is null)
            {
                _logger.LogWarning("REMOTE authentication_failed");
                var permitted = _limits.Allow("auth:" + peer, 10, TimeSpan.FromMinutes(1))
                    && _limits.Allow("auth:global", 100, TimeSpan.FromMinutes(1));
                await Error(context, permitted ? 401 : 429, "authentication_required"); return;
            }
            // All paired devices get exactly the Phase 1 read/apply permissions. No generic service dispatch.
            if (post && !RemoteAuthority.FixedEquals(context.Request.Headers["X-DisplayCore-CSRF"].ToString(), RemoteAuthority.Csrf(cookie!)))
            { await Error(context, 403, "csrf_denied"); return; }
            if (isLogout)
            {
                await authority.RevokeAsync(device.Id, context.RequestAborted);
                context.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/api/v1", HttpOnly = true, Secure = false, SameSite = SameSiteMode.Strict });
                await context.Response.WriteAsJsonAsync(new { Status = "logged_out" }); return;
            }
            if (path == "/api/v1/me")
            {
                await context.Response.WriteAsJsonAsync(new { DeviceId = device.Id, device.Name, authority.Preferences.ServerId,
                    CsrfToken = RemoteAuthority.Csrf(cookie!), Permissions = new[] { "RemoteProfilesRead", "RemoteProfilesApply" } }); return;
            }
            if (isRead)
            {
                var state = (await profiles.ReadAsync(context.RequestAborted)) with
                { AccentColor = ReadAccentColor(), ServerId = authority.Preferences.ServerId };
                await context.Response.WriteAsJsonAsync(path == "/api/v1/profiles" ? (object)state.Profiles : state); return;
            }
            if (!_limits.Allow("apply:" + device.Id, 5, TimeSpan.FromSeconds(10)))
            { await Error(context, 429, "rate_limited"); return; }
            var segments = path!.Split('/');
            if (segments.Length != 6 || !Guid.TryParseExact(segments[4], "D", out var profileId) || profileId == Guid.Empty)
            { await Error(context, 400, "invalid_profile"); return; }
            if (!Running || await authority.AuthenticateAsync(cookie, context.RequestAborted) is null)
            { await Error(context, 401, "authentication_required"); return; }
            _logger.LogInformation("REMOTE profile_apply_requested device={DeviceId} profile={ProfileId}", device.Id, profileId);
            // Do not abandon a Windows transaction when a phone closes its tab or drops Wi-Fi.
            var result = await profiles.ApplyAsync(profileId, _lifetime?.Token ?? CancellationToken.None);
            _logger.LogInformation("REMOTE profile_apply_{Outcome} device={DeviceId} profile={ProfileId} result={Result}",
                result.Succeeded ? "succeeded" : "failed", device.Id, profileId, result.Status);
            context.Response.StatusCode = result.Status == "busy" ? 409 : result.Status == "not_found" ? 404 : result.Succeeded ? 200 : 422;
            await context.Response.WriteAsJsonAsync(result);
        }
        catch (RemoteStateBusyException)
        {
            SetRetryAfter(context, TimeSpan.FromSeconds(1));
            if (!context.Response.HasStarted) await Error(context, 409, "busy");
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The browser can cancel an obsolete read before Apply. This is not a listener failure.
        }
        catch (Exception exception)
        {
            // Never record headers, bodies, cookies, URLs with query strings, or parser exceptions containing input.
            _logger.LogError("REMOTE request_failed type={ErrorType}", exception.GetType().Name);
            if (!context.Response.HasStarted) await Error(context, 500, "request_failed");
        }
        finally
        {
            try
            {
                if (observe && generation == Volatile.Read(ref _generation))
                    _requests.Record(context.Request.Path.Value, context.RequestAborted.IsCancellationRequested ? 0 : context.Response.StatusCode,
                        (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            catch { /* Diagnostic failure must not change authentication, issuance or a profile transaction's result. */ }
        }
    }
    private static async Task<T?> ReadJson<T>(HttpContext context) where T : class
    {
        if (context.Request.ContentType?.Split(';')[0].Trim() != "application/json"
            || context.Request.ContentLength > 4096) return null;
        using var bytes = new MemoryStream();
        var buffer = new byte[512];
        int count;
        while ((count = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) != 0)
        {
            if (bytes.Length + count > 4096) return null;
            bytes.Write(buffer, 0, count);
        }
        try { return JsonSerializer.Deserialize<T>(bytes.ToArray(), Json); }
        catch (JsonException) { return null; }
    }
    private string ReadAccentColor()
    {
        try { return RemoteAccentColor.Normalize(accentColor?.Invoke()); }
        catch (Exception exception)
        {
            _logger.LogWarning("REMOTE accent_unavailable type={ErrorType}", exception.GetType().Name);
            return RemoteAccentColor.Default;
        }
    }

    private static void SetRetryAfter(HttpContext context, TimeSpan delay) =>
        context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds))
            .ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static Task Error(HttpContext context, int status, string error)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { Error = error });
    }
    private static async Task Asset(HttpContext context, string path)
    {
        var asset = RemoteWebAssets.Get(path);
        context.Response.ContentType = asset.ContentType;
        context.Response.ContentLength = asset.Bytes.Length;
        await context.Response.Body.WriteAsync(asset.Bytes, context.RequestAborted);
    }
}
