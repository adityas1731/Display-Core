using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Profiles;
using DisplayCore.Application.Remote;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using DisplayCore.Platform.Windows.Persistence;
using DisplayCore.Platform.Windows.Remote;
using DisplayCore.Remote;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed partial class RemoteControlTests
{
    public TestContext TestContext { get; set; } = null!;
    private static RemoteLanInterface Lan(string ip = "192.168.50.10", string id = "wifi") =>
        new(id, "Wi-Fi", IPAddress.Parse(ip), 24, true, true);

    [TestMethod]
    public async Task Windows_network_catalog_classifies_without_dispatch_guid_errors()
    {
        var log = new CaptureLog<WindowsRemoteNetworkCatalog>();
        var items = await new WindowsRemoteNetworkCatalog(log).GetAsync();
        Assert.IsTrue(items.All(n => n.IsEligible));
        // A Public network legitimately returns no choices; a COM/WMI classification failure must not be hidden.
        Assert.IsFalse(log.Messages.Any(m => m.Contains("classification_unavailable") || m.Contains("AdapterQueryFailed")), string.Join("\n", log.Messages));
    }

    [TestMethod]
    public async Task Default_off_and_disabled_listener_rejects_start()
    {
        var authority = new RemoteAuthority(new Store()); await authority.LoadAsync();
        Assert.IsFalse(authority.Preferences.Enabled);
        Assert.AreEqual(48721, authority.Preferences.Port);
        await using var server = new RemoteServer(authority, new Facade());
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => server.StartAsync(Lan(), 48721));
        Assert.IsFalse(server.Running); Assert.IsNull(server.Address);
    }

    [TestMethod]
    public async Task Deny_new_requests_takes_effect_before_listener_drain()
    {
        var f = await Fixture.Create(); var p = await f.Pair(); f.Server.DenyNewRequests();
        Assert.IsNull(f.Server.Address);
        Assert.AreEqual(503, (await f.Send(f.ApplyPath, "POST", p.Cookie, RemoteAuthority.Csrf(p.Cookie))).Code);
        Assert.AreEqual(0, f.Facade.Applies);
    }

    [TestMethod]
    public async Task Invalid_persisted_settings_fail_closed_and_cannot_be_enabled()
    {
        var store = new Store { Preferences = RemotePreferences.Create() with { Enabled = true, Port = 80 } };
        var authority = new RemoteAuthority(store);
        await Assert.ThrowsExceptionAsync<RemoteControlException>(() => authority.LoadAsync());
        await Assert.ThrowsExceptionAsync<RemoteControlException>(() => authority.ConfigureAsync(true,"wifi",48721));
        Assert.IsNull(await authority.AuthenticateAsync(new string('x',76)));
        Assert.IsFalse(authority.Preferences.Enabled);
    }

    [DataTestMethod]
    [DataRow("0.0.0.0")][DataRow("127.0.0.1")][DataRow("8.8.8.8")][DataRow("169.254.1.2")]
    [DataRow("172.15.1.2")][DataRow("172.32.1.2")][DataRow("::1")][DataRow("::ffff:192.168.50.2")]
    public async Task Unsafe_addresses_cannot_be_bound(string ip)
    {
        var f = await Fixture.Create(); await using var server = f.Server;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => server.StartAsync(Lan(ip), 48721));
    }

    [DataTestMethod]
    [DataRow(false, true, false)][DataRow(true, false, false)][DataRow(true, true, true)]
    public async Task Nonphysical_public_and_tunnel_interfaces_denied(bool physical, bool privateNetwork, bool tunnel)
    {
        var f = await Fixture.Create(); await using var server = f.Server;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => server.StartAsync(
            Lan() with { Physical = physical, PrivateNetwork = privateNetwork, Tunnel = tunnel }, 48721));
    }

    [DataTestMethod]
    [DataRow("192.168.50.45", true)][DataRow("192.168.51.45", false)][DataRow("10.1.1.1", false)]
    [DataRow("8.8.8.8", false)][DataRow("127.0.0.1", true)][DataRow("::ffff:192.168.50.45", false)]
    public void Subnet_is_checked_independently_of_credentials(string ip, bool accepted) =>
        Assert.AreEqual(accepted, Lan().Contains(IPAddress.Parse(ip)));

    [TestMethod]
    public async Task Pairing_is_desktop_initiated_single_use_and_only_hash_is_stored()
    {
        var f = await Fixture.Create();
        Assert.IsNull(await f.Authority.PairApprovedAsync(new string('x',43), null, "Phone", "Safari"));
        var p = await f.Authority.StartPairingAsync();
        Assert.AreEqual(43, p.Token.Length); Assert.AreEqual(6, p.Code.Length);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => f.Authority.PairApprovedAsync(p.Token, null, "Phone", "Safari")));
        var paired = attempts.Single(x => x is not null)!;
        Assert.IsNull(f.Authority.Pairing);
        var json = JsonSerializer.Serialize(f.Store.Preferences);
        Assert.IsFalse(json.Contains(p.Token)); Assert.IsFalse(json.Contains(paired.Cookie[33..]));
        Assert.AreEqual(64, paired.Device.CredentialHash.Length);
        Assert.IsNotNull(await f.Authority.AuthenticateAsync(paired.Cookie));
        Assert.IsFalse(p.ToString().Contains(p.Token)); Assert.IsFalse(paired.ToString().Contains(paired.Cookie));
    }

    [TestMethod]
    public async Task Pairing_expiry_cancel_and_replacement_destroy_old_material()
    {
        var f = await Fixture.Create(); var p = await f.Authority.StartPairingAsync();
        f.Time.Advance(TimeSpan.FromSeconds(60)); await f.Authority.ExpirePairingAsync();
        Assert.IsNull(await f.Authority.PairApprovedAsync(p.Token, null, "Phone", "Safari"));
        p = await f.Authority.StartPairingAsync(); await f.Authority.CancelPairingAsync();
        Assert.IsNull(await f.Authority.PairApprovedAsync(null, p.Code, "Phone", "Safari"));
        p = await f.Authority.StartPairingAsync(); var next = await f.Authority.StartPairingAsync();
        Assert.IsNull(await f.Authority.PairApprovedAsync(p.Token, null, "Phone", "Safari"));
        Assert.IsNotNull(await f.Authority.PairApprovedAsync(null, next.Code, "Phone", "Safari"));
    }

    [TestMethod]
    public async Task Short_code_locks_after_five_failures_globally()
    {
        var f = await Fixture.Create(); var p = await f.Authority.StartPairingAsync();
        for (var i = 0; i < 5; i++) Assert.IsNull(await f.Authority.PairApprovedAsync(null, "wrong!", "Phone", "Safari"));
        Assert.IsNull(f.Authority.Pairing);
        Assert.IsNull(await f.Authority.PairApprovedAsync(null, p.Code, "Phone", "Safari"));
    }

    [TestMethod]
    public async Task Pairing_lifecycle_diagnostics_are_nonsecret_and_cancel_is_not_logged_after_consumption()
    {
        var f = await Fixture.Create();
        var expired = await f.Authority.StartPairingAsync();
        f.Time.Advance(TimeSpan.FromSeconds(60));
        Assert.IsNull(await f.Authority.PairApprovedAsync(expired.Token, null, "Phone", "Safari"));
        Assert.IsNull(f.Authority.Pairing);

        var cancelled = await f.Authority.StartPairingAsync();
        await f.Authority.CancelPairingAsync();
        Assert.IsNull(await f.Authority.PairApprovedAsync(null, cancelled.Code, "Phone", "Safari"));
        Assert.AreEqual(0, f.Authority.Preferences.Devices.Count);

        var consumed = await f.Authority.StartPairingAsync();
        var paired = await f.Authority.PairApprovedAsync(consumed.Token, null, "Phone", "Safari");
        Assert.IsNotNull(paired);
        await f.Authority.CancelPairingAsync(); // Dialog cleanup must not mislabel success as cancellation.
        Assert.IsNull(await f.Authority.PairApprovedAsync(consumed.Token, null, "Other", "Safari"));
        Assert.AreEqual(1, f.Authority.Preferences.Devices.Count);
        Assert.IsNotNull(await f.Authority.AuthenticateAsync(paired.Cookie));

        var logs = string.Join("\n", f.AuthorityLog.Messages);
        StringAssert.Contains(logs, "REMOTE pairing_expired");
        StringAssert.Contains(logs, "REMOTE pairing_rejected reason=expired");
        StringAssert.Contains(logs, "REMOTE pairing_rejected reason=no_active_session");
        Assert.AreEqual(1, f.AuthorityLog.Messages.Count(m => m.Contains("REMOTE pairing_cancelled")));
        foreach (var secret in new[] { expired.Token, expired.Code, cancelled.Token, cancelled.Code,
            consumed.Token, consumed.Code, paired.Cookie, paired.Cookie[33..], RemoteAuthority.Csrf(paired.Cookie) })
            Assert.IsFalse(logs.Contains(secret));
    }

    [TestMethod]
    public async Task Pairing_failure_diagnostics_count_attempts_without_material_and_fresh_session_recovers()
    {
        var f = await Fixture.Create();
        var locked = await f.Authority.StartPairingAsync();
        var incorrect = locked.Code == "000000" ? "000001" : "000000";
        for (var attempt = 1; attempt <= 5; attempt++)
            Assert.IsNull(await f.Authority.PairApprovedAsync(null, incorrect, "Phone", "Safari"));
        Assert.IsNull(f.Authority.Pairing);
        Assert.IsNull(await f.Authority.PairApprovedAsync(null, locked.Code, "Phone", "Safari"));
        var logs = string.Join("\n", f.AuthorityLog.Messages);
        for (var attempt = 1; attempt <= 5; attempt++)
            StringAssert.Contains(logs, "REMOTE pairing_failed reason=invalid_material attempt=" + attempt);
        StringAssert.Contains(logs, "REMOTE pairing_rejected reason=attempt_limit");
        Assert.IsFalse(logs.Contains(locked.Token));
        Assert.IsFalse(logs.Contains(locked.Code));
        Assert.IsFalse(logs.Contains(incorrect));

        var fresh = await f.Authority.StartPairingAsync();
        Assert.IsNotNull(await f.Authority.PairApprovedAsync(null, fresh.Code, "Phone", "Safari"));
    }

    [TestMethod]
    public async Task Paired_credential_survives_restart_off_on_but_not_revocation_or_expiry()
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        var restarted = new RemoteAuthority(f.Store, f.Time); await restarted.LoadAsync();
        Assert.IsNotNull(await restarted.AuthenticateAsync(paired.Cookie));
        await restarted.ConfigureAsync(false, "wifi", 48721);
        Assert.IsNull(await restarted.AuthenticateAsync(paired.Cookie));
        await restarted.ConfigureAsync(true, "wifi", 48721);
        Assert.IsNotNull(await restarted.AuthenticateAsync(paired.Cookie));
        await restarted.RevokeAsync(paired.Device.Id);
        Assert.IsNull(await restarted.AuthenticateAsync(paired.Cookie));
        var p = await restarted.StartPairingAsync(); var other = await restarted.PairApprovedAsync(p.Token, null, "Second", "Chrome");
        f.Time.Advance(TimeSpan.FromDays(31));
        Assert.IsNull(await restarted.AuthenticateAsync(other!.Cookie));
    }

    [TestMethod]
    public async Task Revoke_all_and_failed_revocation_persistence_fail_closed()
    {
        var f = await Fixture.Create(); var first = await f.Pair(); var second = await f.Pair();
        await f.Authority.RevokeAsync(null);
        Assert.IsNull(await f.Authority.AuthenticateAsync(first.Cookie)); Assert.IsNull(await f.Authority.AuthenticateAsync(second.Cookie));
        var third = await f.Pair(); f.Store.ThrowOnSave = true;
        await Assert.ThrowsExceptionAsync<IOException>(() => f.Authority.RevokeAsync(third.Device.Id));
        Assert.IsNull(await f.Authority.AuthenticateAsync(third.Cookie));
    }

    [TestMethod]
    public async Task Invalid_or_tampered_credentials_and_metadata_are_not_identity()
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        foreach (var cookie in new[] { "", "Phone", "Safari", paired.Cookie[..33] + new string('x',43), Guid.NewGuid().ToString("N") + paired.Cookie[32..] })
            Assert.IsNull(await f.Authority.AuthenticateAsync(cookie));
        Assert.IsNull(await f.Authority.PairApprovedAsync(null, "000000", "Phone", "Safari"));
    }

    [DataTestMethod]
    [DataRow("/api/v1/profiles", "GET")][DataRow("/api/v1/state", "GET")][DataRow("/api/v1/me", "GET")]
    [DataRow("/api/v1/profiles/00000000-0000-0000-0000-000000000001/apply", "POST")]
    public async Task Unpaired_requests_never_reach_profile_services(string path, string method)
    {
        var f = await Fixture.Create(); var response = await f.Send(path, method);
        Assert.AreEqual(401, response.Code); Assert.AreEqual(0, f.Facade.Reads + f.Facade.Applies);
        Assert.IsFalse(response.Body.Contains("Laptop"));
    }

    [TestMethod]
    public async Task Public_info_and_static_assets_contain_no_privileged_data_or_secrets()
    {
        var f = await Fixture.Create(); var p = await f.Authority.StartPairingAsync();
        foreach (var path in new[] { "/api/v1/public/info", "/", "/pair", "/app.js", "/app.css" })
        {
            var r = await f.Send(path); Assert.AreEqual(200, r.Code);
            Assert.IsFalse(r.Body.Contains(p.Token)); Assert.IsFalse(r.Body.Contains(p.Code));
            Assert.IsFalse(r.Body.Contains(f.Facade.Profile.Id.ToString()));
            Assert.AreEqual("nosniff", r.Headers["X-Content-Type-Options"].ToString());
            StringAssert.Contains(r.Headers["Content-Security-Policy"].ToString(), "frame-ancestors 'none'");
            Assert.IsFalse(r.Headers.ContainsKey("Access-Control-Allow-Origin"));
        }
        Assert.AreEqual(0, f.Facade.Reads);
    }

    [TestMethod]
    public void Windows_remote_appearance_reads_the_current_windows_accent()
    {
        var color = new global::Windows.UI.ViewManagement.UISettings()
            .GetColorValue(global::Windows.UI.ViewManagement.UIColorType.Accent);
        Assert.AreEqual($"#{color.R:X2}{color.G:X2}{color.B:X2}", WindowsRemoteAppearance.GetAccentColor());
    }

    [DataTestMethod]
    [DataRow(null, "#007A55")][DataRow("", "#007A55")][DataRow("red", "#007A55")]
    [DataRow("#fff", "#007A55")][DataRow("#FFFFFFFF", "#007A55")]
    [DataRow("#FFFFFF;url(secret)", "#007A55")][DataRow("#12abEF", "#12ABEF")]
    public void Remote_accent_only_accepts_opaque_hex_rgb(string? color, string expected) =>
        Assert.AreEqual(expected, RemoteAccentColor.Normalize(color));

    [TestMethod]
    public async Task Remote_accent_updates_without_restart_and_does_not_grant_profile_access()
    {
        var color = "#123456"; var f = await Fixture.Create(() => color);
        var info = await f.Send("/api/v1/public/info");
        Assert.AreEqual(200, info.Code);
        using (var json = JsonDocument.Parse(info.Body))
        {
            Assert.AreEqual("#123456", json.RootElement.GetProperty("accentColor").GetString());
            Assert.AreEqual(3, json.RootElement.EnumerateObject().Count());
        }
        Assert.AreEqual(0, f.Facade.Reads);
        Assert.AreEqual(401, (await f.Send("/api/v1/state")).Code);
        var paired = await f.Pair();
        color = "#ffcc00";
        using (var json = JsonDocument.Parse((await f.Send("/api/v1/state", cookie: paired.Cookie)).Body))
            Assert.AreEqual("#FFCC00", json.RootElement.GetProperty("accentColor").GetString());
        using (var json = JsonDocument.Parse((await f.Send("/api/v1/public/info")).Body))
            Assert.AreEqual("#FFCC00", json.RootElement.GetProperty("accentColor").GetString());
        color = "#123456;url(secret)";
        using (var json = JsonDocument.Parse((await f.Send("/api/v1/public/info")).Body))
            Assert.AreEqual(RemoteAccentColor.Default, json.RootElement.GetProperty("accentColor").GetString());
        Assert.AreEqual(1, f.Authority.Preferences.Devices.Count);
    }

    [TestMethod]
    public async Task Remote_accent_failure_is_safe_and_does_not_break_existing_pairing_or_reads()
    {
        var f = await Fixture.Create(() => throw new InvalidOperationException("private diagnostic detail"));
        var paired = await f.Pair();
        foreach (var path in new[] { "/api/v1/public/info", "/api/v1/state" })
        {
            var response = await f.Send(path, cookie: paired.Cookie);
            Assert.AreEqual(200, response.Code);
            Assert.IsFalse(response.Body.Contains("private diagnostic detail"));
            using var json = JsonDocument.Parse(response.Body);
            Assert.AreEqual(RemoteAccentColor.Default, json.RootElement.GetProperty("accentColor").GetString());
        }
        Assert.IsNotNull(await f.Authority.AuthenticateAsync(paired.Cookie));
        Assert.IsFalse(string.Join("\n", f.ServerLog.Messages).Contains("private diagnostic detail"));
    }

    [TestMethod]
    public async Task Valid_pair_exchange_sets_http_only_strict_restricted_cookie()
    {
        var f = await Fixture.Create(); var p = await f.Authority.StartPairingAsync();
        var r = await f.PairExchange(JsonSerializer.Serialize(new { code = p.Code, name = "iPhone" }));
        Assert.AreEqual(200, r.Code);
        var cookie = r.Headers.SetCookie.ToString();
        StringAssert.StartsWith(cookie, "dc_remote_lan=");
        StringAssert.Contains(cookie, "httponly"); StringAssert.Contains(cookie, "samesite=strict"); StringAssert.Contains(cookie, "path=/api/v1");
        Assert.IsFalse(cookie.Contains("secure", StringComparison.OrdinalIgnoreCase)); // Intentional trusted-LAN HTTP.
        Assert.IsFalse(r.Body.Contains(p.Token));
    }

    [DataTestMethod]
    [DataRow("{broken")][DataRow("{}")] [DataRow("null")]
    [DataRow("{\"token\":\"x\",\"code\":\"123456\",\"name\":\"Phone\"}")]
    [DataRow("{\"token\":\"x\",\"name\":\"Phone\",\"execute\":\"powershell\"}")]
    public async Task Malformed_pairing_never_issues_credentials(string body)
    {
        var f = await Fixture.Create(); await f.Authority.StartPairingAsync();
        var r = await f.Send("/api/v1/pair", "POST", body: body);
        Assert.IsTrue(r.Code is 400 or 401); Assert.AreEqual(0, f.Authority.Preferences.Devices.Count);
        Assert.IsFalse(r.Headers.ContainsKey("Set-Cookie"));
    }

    [TestMethod]
    public async Task Pairing_payload_is_bounded_and_strict_json_only()
    {
        var f = await Fixture.Create(); await f.Authority.StartPairingAsync();
        Assert.AreEqual(400, (await f.Send("/api/v1/pair", "POST", body: new string('x',4097))).Code);
        Assert.AreEqual(400, (await f.Send("/api/v1/pair", "POST", body: "{}", contentType: "text/plain")).Code);
    }

    [TestMethod]
    public async Task Distributed_pairing_and_auth_failures_are_rate_limited()
    {
        var f = await Fixture.Create(); await f.Authority.StartPairingAsync();
        for (var i=0; i<5; i++) Assert.AreEqual(401, (await f.Send("/api/v1/pair", "POST", body: "{}", peer: "192.168.50."+(20+i))).Code);
        Assert.AreEqual(429, (await f.Send("/api/v1/pair", "POST", body: "{}", peer: "192.168.50.99")).Code);
        for (var i=0; i<10; i++) Assert.AreEqual(401, (await f.Send("/api/v1/me")).Code);
        Assert.AreEqual(429, (await f.Send("/api/v1/me")).Code);
    }

    [TestMethod]
    public void Rate_limit_retry_delay_reports_original_window_without_extending_it()
    {
        var clock = new Clock(); var limits = new RemoteRateLimits(clock);
        for (var i = 0; i < 5; i++)
        {
            Assert.IsTrue(limits.Allow("pairing:global", 5, TimeSpan.FromSeconds(60), out var admittedDelay));
            Assert.AreEqual(TimeSpan.Zero, admittedDelay);
        }
        clock.Advance(TimeSpan.FromSeconds(12.25));
        Assert.IsFalse(limits.Allow("pairing:global", 5, TimeSpan.FromSeconds(60), out var retry));
        Assert.AreEqual(TimeSpan.FromSeconds(47.75), retry);
        clock.Advance(TimeSpan.FromSeconds(47.5));
        Assert.IsFalse(limits.Allow("pairing:global", 5, TimeSpan.FromSeconds(60), out retry));
        Assert.AreEqual(TimeSpan.FromSeconds(.25), retry);
        clock.Advance(TimeSpan.FromSeconds(.25));
        Assert.IsTrue(limits.Allow("pairing:global", 5, TimeSpan.FromSeconds(60), out retry));
        Assert.AreEqual(TimeSpan.Zero, retry);
    }

    [TestMethod]
    public async Task Pairing_retry_after_is_remaining_time_and_recovery_requires_fresh_material()
    {
        var f = await Fixture.Create(); var old = await f.Authority.StartPairingAsync();
        var wrong = old.Code == "000000" ? "000001" : "000000";
        for (var i = 0; i < 5; i++)
            Assert.AreEqual(401, (await f.Send("/api/v1/pair", "POST",
                body: JsonSerializer.Serialize(new { code = wrong, name = "Phone" }))).Code);
        Assert.IsNull(f.Authority.Pairing);
        f.Time.Advance(TimeSpan.FromSeconds(12.25));
        var premature = await f.Authority.StartPairingAsync(); // New desktop sessions do not reset the global limiter.
        var blocked = await f.Send("/api/v1/pair", "POST",
            body: JsonSerializer.Serialize(new { code = premature.Code, name = "Phone" }));
        Assert.AreEqual(429, blocked.Code);
        Assert.AreEqual("48", blocked.Headers.RetryAfter.ToString());
        Assert.IsFalse(blocked.Headers.ContainsKey("Set-Cookie"));
        Assert.AreEqual(0, f.Authority.Preferences.Devices.Count);
        f.Time.Advance(TimeSpan.FromSeconds(47.75));
        Assert.AreEqual(401, (await f.Send("/api/v1/pair", "POST",
            body: JsonSerializer.Serialize(new { code = old.Code, name = "Phone" }))).Code);
        Assert.AreEqual(0, f.Authority.Preferences.Devices.Count);
        var fresh = await f.Authority.StartPairingAsync();
        Assert.AreEqual(TimeSpan.FromSeconds(60), fresh.ExpiresAt - f.Time.GetUtcNow());
        var success = await f.PairExchange(JsonSerializer.Serialize(new { code = fresh.Code, name = "Phone" }));
        Assert.AreEqual(200, success.Code);
        Assert.AreEqual(1, f.Authority.Preferences.Devices.Count);
    }

    [TestMethod]
    public async Task General_request_limit_also_returns_retry_after_without_extending_pairing_expiry()
    {
        var f = await Fixture.Create(); var pairing = await f.Authority.StartPairingAsync();
        for (var i = 0; i < 180; i++) Assert.AreEqual(200, (await f.Send("/api/v1/public/info")).Code);
        var blocked = await f.Send("/api/v1/pair", "POST",
            body: JsonSerializer.Serialize(new { code = pairing.Code, name = "Phone" }));
        Assert.AreEqual(429, blocked.Code); Assert.AreEqual("60", blocked.Headers.RetryAfter.ToString());
        Assert.IsFalse(blocked.Headers.ContainsKey("Set-Cookie"));
        f.Time.Advance(TimeSpan.FromSeconds(60));
        Assert.AreEqual(401, (await f.Send("/api/v1/pair", "POST",
            body: JsonSerializer.Serialize(new { code = pairing.Code, name = "Phone" }))).Code);
        Assert.IsNull(f.Authority.Pairing); Assert.AreEqual(0, f.Authority.Preferences.Devices.Count);
    }

    [TestMethod]
    public async Task Authenticated_reads_are_minimal_and_revocation_is_immediate()
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        var r = await f.Send("/api/v1/profiles", cookie: paired.Cookie);
        Assert.AreEqual(200, r.Code); StringAssert.Contains(r.Body, "Laptop");
        Assert.IsFalse(r.Body.Contains("CredentialHash")); Assert.IsFalse(r.Body.Contains("DeviceIdentity"));
        var me = await f.Send("/api/v1/me", cookie: paired.Cookie);
        StringAssert.Contains(me.Body, "RemoteProfilesRead"); StringAssert.Contains(me.Body, "RemoteProfilesApply");
        await f.Authority.RevokeAsync(paired.Device.Id);
        Assert.AreEqual(401, (await f.Send("/api/v1/profiles", cookie: paired.Cookie)).Code);
        Assert.AreEqual(1, f.Facade.Reads);
    }

    [DataTestMethod]
    [DataRow(null)][DataRow("")][DataRow("wrong")]
    public async Task Missing_or_invalid_csrf_denied_before_mutation(string? csrf)
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        var r = await f.Send(f.ApplyPath, "POST", paired.Cookie, csrf);
        Assert.AreEqual(403, r.Code); Assert.AreEqual(0, f.Facade.Applies);
    }

    [DataTestMethod]
    [DataRow(null)][DataRow("null")][DataRow("http://evil.example")][DataRow("http://192.168.50.10:48722")]
    public async Task Cross_origin_and_missing_origin_denied(string? origin)
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        var r = await f.Send(f.ApplyPath, "POST", paired.Cookie, RemoteAuthority.Csrf(paired.Cookie), origin: origin);
        Assert.AreEqual(403, r.Code); Assert.AreEqual(0, f.Facade.Applies);
    }

    [TestMethod]
    public async Task Outside_subnet_and_rebinding_host_denied_even_with_valid_session()
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        Assert.AreEqual(403, (await f.Send("/api/v1/profiles", cookie: paired.Cookie, peer: "192.168.51.5")).Code);
        Assert.AreEqual(403, (await f.Send("/api/v1/profiles", cookie: paired.Cookie, host: "evil.example:48721")).Code);
        Assert.AreEqual(0, f.Facade.Reads);
    }

    [DataTestMethod]
    [DataRow("/api/execute", "POST")][DataRow("/api/v1/profiles", "POST")][DataRow("/api/v1/settings", "POST")]
    [DataRow("/api/v1/files", "GET")][DataRow("/api/v1/logs", "GET")][DataRow("/api/v1/pair/start", "POST")]
    [DataRow("/api/v1/profiles/00000000-0000-0000-0000-000000000001", "DELETE")][DataRow("/api/v1/profiles", "OPTIONS")]
    public async Task Even_paired_devices_have_no_unlisted_actions(string path, string method)
    {
        var f = await Fixture.Create(); var paired = await f.Pair();
        Assert.AreEqual(404, (await f.Send(path, method, paired.Cookie, RemoteAuthority.Csrf(paired.Cookie))).Code);
        Assert.AreEqual(0, f.Facade.Reads+f.Facade.Applies);
    }

    [TestMethod]
    public async Task Valid_apply_rate_limit_and_logout_revoke_this_device_only()
    {
        var f = await Fixture.Create(); var paired = await f.Pair(); var other = await f.Pair();
        for(var i=0;i<5;i++) Assert.AreEqual(200, (await f.Send(f.ApplyPath,"POST",paired.Cookie,RemoteAuthority.Csrf(paired.Cookie))).Code);
        Assert.AreEqual(429,(await f.Send(f.ApplyPath,"POST",paired.Cookie,RemoteAuthority.Csrf(paired.Cookie))).Code);
        Assert.AreEqual(5,f.Facade.Applies);
        Assert.AreEqual(200,(await f.Send("/api/v1/logout","POST",paired.Cookie,RemoteAuthority.Csrf(paired.Cookie))).Code);
        Assert.IsNull(await f.Authority.AuthenticateAsync(paired.Cookie)); Assert.IsNotNull(await f.Authority.AuthenticateAsync(other.Cookie));
    }

    [TestMethod]
    public async Task Invalid_profile_id_and_exception_are_safe_and_do_not_disclose_internals()
    {
        var f=await Fixture.Create();var p=await f.Pair();
        Assert.AreEqual(400,(await f.Send("/api/v1/profiles/not-a-guid/apply","POST",p.Cookie,RemoteAuthority.Csrf(p.Cookie))).Code);
        f.Facade.Throw=true;
        var r=await f.Send(f.ApplyPath,"POST",p.Cookie,RemoteAuthority.Csrf(p.Cookie));
        Assert.AreEqual(500,r.Code); Assert.IsFalse(r.Body.Contains("C:\\")); Assert.IsFalse(r.Body.Contains("stack"));
    }

    [TestMethod]
    public async Task Normal_logs_never_contain_pairing_credentials_or_csrf()
    {
        var f=await Fixture.Create(); var pairing=await f.Authority.StartPairingAsync();
        var p=(await f.Authority.PairApprovedAsync(pairing.Token,null,"Phone","Safari"))!;
        await f.Send(f.ApplyPath,"POST",p.Cookie,RemoteAuthority.Csrf(p.Cookie)); await f.Authority.RevokeAsync(p.Device.Id);
        var logs=string.Join("\n",f.AuthorityLog.Messages.Concat(f.ServerLog.Messages));
        foreach(var secret in new[]{pairing.Token,pairing.Code,p.Cookie,p.Cookie[33..],RemoteAuthority.Csrf(p.Cookie)}) Assert.IsFalse(logs.Contains(secret));
        StringAssert.Contains(logs,"REMOTE pairing_succeeded"); StringAssert.Contains(logs,"REMOTE profile_apply_succeeded");
    }

    [TestMethod]
    public async Task Persisted_hash_and_server_id_round_trip_without_plaintext_credentials()
    {
        var directory=Path.Combine(Path.GetTempPath(),"DisplayCore-remote-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var path=Path.Combine(directory,"remote-control.json");
        try
        {
            var authority=new RemoteAuthority(new JsonRemoteControlStore(path));await authority.LoadAsync();await authority.ConfigureAsync(true,"wifi",48721);
            var pairing=await authority.StartPairingAsync();var p=(await authority.PairApprovedAsync(pairing.Token,null,"iPhone","Safari"))!;
            var serialized=await File.ReadAllTextAsync(path); Assert.IsFalse(serialized.Contains(p.Cookie[33..]));Assert.IsFalse(serialized.Contains(pairing.Token));
            var restarted=new RemoteAuthority(new JsonRemoteControlStore(path));await restarted.LoadAsync();
            Assert.AreEqual(authority.Preferences.ServerId,restarted.Preferences.ServerId);Assert.IsNotNull(await restarted.AuthenticateAsync(p.Cookie));
        }
        finally { Directory.Delete(directory,true); }
    }

    [TestMethod]
    public async Task Lifecycle_same_adapter_dhcp_disconnect_reconnect_and_shutdown_no_fallback()
    {
        var f=await Fixture.Create();var listener=new Listener();var networks=new Networks { Items=[Lan(),Lan("10.20.0.10","ethernet")] };
        await using var controller=new RemoteControlController(f.Authority,listener,networks);
        await controller.InitializeAsync(); Assert.IsTrue(listener.Running);
        Assert.AreEqual("wifi",listener.Last!.Id); Assert.AreEqual(Lan().Address,listener.Last.Address);
        var p=await f.Pair(); networks.Items=[Lan("192.168.50.11"),Lan("10.20.0.10","ethernet")];await controller.ReconcileAsync();
        Assert.AreEqual("http://192.168.50.11:48721",controller.Address);
        Assert.AreEqual("192.168.50.11", f.Authority.Preferences.SelectedAddress);
        Assert.IsNotNull(await f.Authority.AuthenticateAsync(p.Cookie));
        networks.Items=[Lan("10.20.0.10","ethernet")];await controller.ReconcileAsync();Assert.IsFalse(listener.Running);
        networks.Items=[Lan("192.168.50.11")];await controller.ReconcileAsync();Assert.IsTrue(listener.Running);
        await controller.ConfigureAsync(false,Lan("192.168.50.11").SelectionKey,48721);Assert.IsFalse(listener.Running);
        await controller.ConfigureAsync(true,Lan("192.168.50.11").SelectionKey,48721);Assert.IsTrue(listener.Running);
        await controller.DisposeAsync();Assert.IsFalse(listener.Running);
    }

    [TestMethod]
    public async Task Shutdown_denies_admission_before_lifetime_cancellation_and_watcher_cleanup()
    {
        var f = await Fixture.Create();
        var listener = new Listener();
        bool? acceptingAtCancellation = null;
        var networks = new CancellationObservingNetworks(() => acceptingAtCancellation = listener.Running);
        await using var controller = new RemoteControlController(f.Authority, listener, networks);
        await controller.InitializeAsync();
        Assert.IsTrue(listener.Running);

        await controller.DisposeAsync();

        Assert.AreEqual(false, acceptingAtCancellation);
        Assert.IsFalse(listener.Running);
        Assert.IsTrue(f.Authority.Preferences.Enabled); // Exit must not persist Off or revoke devices.
    }

    [TestMethod]
    public async Task Multiple_adapters_require_explicit_selection_and_port_conflict_does_not_pick_another_port()
    {
        var authority=new RemoteAuthority(new Store());var listener=new Listener();var networks=new Networks { Items=[Lan(),Lan("10.20.0.10","ethernet")] };
        await using var controller=new RemoteControlController(authority,listener,networks);await controller.InitializeAsync();
        await Assert.ThrowsExceptionAsync<RemoteControlException>(()=>controller.ConfigureAsync(true,null,48721));Assert.IsFalse(listener.Running);
        listener.Conflict=true;await controller.ConfigureAsync(true,Lan().SelectionKey,48721);
        Assert.IsFalse(listener.Running);Assert.AreEqual(48721,listener.Port);StringAssert.Contains(controller.Status,"48721");
    }

    [TestMethod]
    public async Task Selected_address_on_multi_address_adapter_persists_and_unsafe_network_change_stops()
    {
        var authority=new RemoteAuthority(new Store());var listener=new Listener();
        var networks=new Networks { Items=[Lan(),Lan("192.168.50.11")] };
        await using var controller=new RemoteControlController(authority,listener,networks);await controller.InitializeAsync();
        await controller.ConfigureAsync(true,Lan("192.168.50.11").SelectionKey,48721);
        await controller.ReconcileAsync(); Assert.AreEqual("192.168.50.11",listener.Last!.Address.ToString());
        Assert.AreEqual("192.168.50.11",authority.Preferences.SelectedAddress);
        networks.Items=[Lan() with { PrivateNetwork=false }]; await controller.ReconcileAsync();Assert.IsFalse(listener.Running);
    }

    [TestMethod]
    public async Task Api_surfaces_real_busy_missing_and_rollback_outcomes()
    {
        var f=await Fixture.Create();var p=await f.Pair();
        foreach(var (status,code) in new[]{("busy",409),("not_found",404),("validation_rejected",422),("rollback_succeeded",422),("rollback_failed",422)})
        {
            f.Facade.Result=new(status,RollbackAttempted:status.StartsWith("rollback"),RollbackSucceeded:status=="rollback_succeeded");
            var r=await f.Send(f.ApplyPath,"POST",p.Cookie,RemoteAuthority.Csrf(p.Cookie));
            Assert.AreEqual(code,r.Code);StringAssert.Contains(r.Body,status);
        }
    }

    [TestMethod]
    public async Task Actual_kestrel_binds_only_selected_private_address_and_disposes_listener()
    {
        var catalog = new WindowsRemoteNetworkCatalog(new CaptureLog<WindowsRemoteNetworkCatalog>());
        var network = (await catalog.GetAsync()).FirstOrDefault();
        if(network is null){Assert.Inconclusive("No eligible Windows Private physical LAN is available. A Public network must not be treated as trusted just for this binding test.");return;}
        var ip = network.Address;
        var reservation=new TcpListener(ip,0);reservation.Start();var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        var f=await Fixture.Create();await using var server=new RemoteServer(f.Authority,f.Facade);
        await server.StartAsync(network,port);
        Assert.IsTrue(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e=>e.Address.Equals(ip)&&e.Port==port));
        Assert.IsFalse(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e=>e.Port==port&&(e.Address.Equals(IPAddress.Any)||e.Address.Equals(IPAddress.IPv6Any))));
        using var client=new HttpClient(new SocketsHttpHandler { UseProxy=false });
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync(server.Address+"/api/v1/profiles")).StatusCode);
        await server.StopAsync();Assert.IsFalse(server.Running);
        Assert.IsFalse(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e=>e.Port==port));
    }

    [TestMethod]
    public async Task Facade_current_is_fresh_identity_topology_not_name_or_last_applied()
    {
        var profiles=new Profiles();var displays=new Displays(profiles.Profile.Displays[0]);var commands=new ProfileCommandService(profiles);
        var facade=new RemoteProfileFacade(profiles,commands,displays);
        Assert.AreEqual(profiles.Profile.Id,(await facade.ReadAsync(default)).CurrentProfileId);
        displays.Rate=new(120,1); Assert.AreEqual("Custom",(await facade.ReadAsync(default)).CurrentProfile);
        displays.Rate=new(60000,1000);Assert.AreEqual(profiles.Profile.Id,(await facade.ReadAsync(default)).CurrentProfileId);
        displays.Trusted=false;Assert.IsNull((await facade.ReadAsync(default)).CurrentProfileId);
    }

    [TestMethod]
    public async Task Facade_existing_profile_path_busy_gate_and_missing_profile()
    {
        var profiles=new Profiles();var gate=new DisplayMutationCoordinator();var commands=new ProfileCommandService(profiles,mutations:gate);
        var facade=new RemoteProfileFacade(profiles,commands,new Displays(profiles.Profile.Displays[0]));
        using(var confirmation=gate.TryAcquire())
        {
            Assert.AreEqual("busy",(await facade.ApplyAsync(profiles.Profile.Id,default)).Status);
            Assert.IsFalse((await commands.ApplyAsync(profiles.Profile.Id,"Laptop",ProfileCommandSource.MainWindow)).Accepted);
            Assert.AreEqual(0,profiles.Applies);
        }
        Assert.AreEqual("not_found",(await facade.ApplyAsync(Guid.NewGuid(),default)).Status);
        var blocker=new TaskCompletionSource<ProfileApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);profiles.Pending=blocker.Task;
        var first=facade.ApplyAsync(profiles.Profile.Id,default);
        Assert.AreEqual("busy",(await facade.ApplyAsync(profiles.Profile.Id,default)).Status);
        Assert.IsNull(gate.TryAcquire());
        blocker.SetResult(new(ProfileApplyStatus.Applied,[],true,FinalTopologyVerified:true));Assert.IsTrue((await first).Succeeded);
        Assert.AreEqual(1,profiles.Applies);Assert.IsFalse(gate.IsBusy);
    }

    [DataTestMethod]
    [DataRow(ProfileApplyStatus.FailedBeforeMutation,false,"validation_rejected")]
    [DataRow(ProfileApplyStatus.Unavailable,false,"validation_rejected")][DataRow(ProfileApplyStatus.Ambiguous,false,"validation_rejected")]
    [DataRow(ProfileApplyStatus.RolledBack,false,"rollback_succeeded")][DataRow(ProfileApplyStatus.RollbackFailed,false,"rollback_failed")]
    [DataRow(ProfileApplyStatus.PartiallyApplied,false,"verification_failed")][DataRow(ProfileApplyStatus.Applied,false,"verification_failed")]
    [DataRow(ProfileApplyStatus.Applied,true,"success")]
    public void Real_results_preserve_verification_and_rollback_fields(ProfileApplyStatus status,bool verified,string expected)
    {
        var result=RemoteProfileFacade.From(new(status,["private Windows diagnostic"],true,true,status==ProfileApplyStatus.RolledBack,verified));
        Assert.AreEqual(expected,result.Status);Assert.AreEqual(status==ProfileApplyStatus.Applied&&verified,result.Succeeded);
        Assert.IsTrue(result.NativeMutationAttempted);Assert.IsTrue(result.RollbackAttempted);Assert.AreEqual(verified,result.FinalTopologyVerified);
        Assert.IsFalse(JsonSerializer.Serialize(result).Contains("private Windows"));
    }

    private static RemoteNetworkCandidate Candidate(string description = "Physical Wi-Fi", string category = "Private",
        string ip = "192.168.50.10", string type = "Wireless80211", string status = "Up", bool physical = true) =>
        new("wifi", "Wi-Fi", description, type, status, category, IPAddress.Parse(ip), 24, physical, true);

    [TestMethod]
    public async Task Failed_off_persistence_cannot_reopen_listener_on_next_reconcile()
    {
        var store = new Store(); var listener = new Listener(); var networks = new Networks { Items = [Lan()] };
        await using var controller = new RemoteControlController(new RemoteAuthority(store), listener, networks);
        await controller.InitializeAsync(); await controller.ConfigureAsync(true, null, 48721); Assert.IsTrue(listener.Running);
        store.ThrowOnSave = true;
        await Assert.ThrowsExceptionAsync<IOException>(() => controller.ConfigureAsync(false, null, -1));
        Assert.IsFalse(controller.RequestedEnabled); Assert.IsFalse(listener.Running);
        await controller.ReconcileAsync(); Assert.IsFalse(listener.Running); Assert.IsNull(controller.Address);
    }

    [TestMethod]
    public void Port_preflight_detects_occupied_and_available_endpoint_without_wildcard_binding()
    {
        var reservation = new TcpListener(IPAddress.Loopback, 0); reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        try { Assert.IsTrue(RemoteStartupFailure.PortInUse(IPAddress.Loopback, port)); }
        finally { reservation.Stop(); }
        Assert.IsFalse(RemoteStartupFailure.PortInUse(IPAddress.Loopback, port));
    }

    [TestMethod]
    public async Task Multi_address_stale_selection_and_discovery_failure_are_specific()
    {
        var listener = new Listener(); var networks = new Networks { Items = [Lan(), Lan("192.168.50.11")] };
        await using var controller = new RemoteControlController(new RemoteAuthority(new Store()), listener, networks);
        await controller.InitializeAsync();
        var error = await Assert.ThrowsExceptionAsync<RemoteControlException>(() => controller.ConfigureAsync(true, Lan("192.168.50.99").SelectionKey, 48721));
        Assert.AreEqual("SelectedAddressUnavailable", error.Reason); Assert.IsFalse(listener.Running);
        networks.Items = []; networks.DiscoveryFailure = "NetworkDiscoveryFailed";
        error = await Assert.ThrowsExceptionAsync<RemoteControlException>(() => controller.ConfigureAsync(true, null, 48721));
        Assert.AreEqual("NetworkDiscoveryFailed", error.Reason); Assert.IsFalse(listener.Running);
    }

    [DataTestMethod]
    [DataRow("Physical Wi-Fi", "Private", "192.168.50.10", "Wireless80211", "Up", true, null)]
    [DataRow("Physical Ethernet", "Private", "10.50.0.10", "Ethernet", "Up", true, null)]
    [DataRow("Physical Wi-Fi", "Public", "192.168.50.10", "Wireless80211", "Up", true, "NetworkCategoryPublic")]
    [DataRow("Physical Wi-Fi", "Domain", "192.168.50.10", "Wireless80211", "Up", true, "NetworkCategoryUntrusted")]
    [DataRow("Physical Wi-Fi", "Unknown", "192.168.50.10", "Wireless80211", "Up", true, "NetworkCategoryUntrusted")]
    [DataRow("Physical Wi-Fi", "Private", "169.254.1.20", "Wireless80211", "Up", true, "ApipaAddress")]
    [DataRow("Physical Wi-Fi", "Private", "8.8.8.8", "Wireless80211", "Up", true, "NotPrivateIpv4")]
    [DataRow("Physical Wi-Fi", "Private", "192.168.50.10", "Wireless80211", "Down", true, "InterfaceDown")]
    [DataRow("VirtualBox Host-Only Ethernet Adapter", "Private", "192.168.56.1", "Ethernet", "Up", true, "TunnelOrVirtualInterface")]
    [DataRow("Cloudflare WARP", "Private", "10.0.0.2", "Ethernet", "Up", false, "TunnelOrVirtualInterface")]
    [DataRow("VPN tunnel", "Private", "10.0.0.2", "Tunnel", "Up", false, "TunnelOrVirtualInterface")]
    [DataRow("Hyper-V Virtual Adapter", "Private", "172.20.0.1", "Ethernet", "Up", true, "TunnelOrVirtualInterface")]
    [DataRow("WSL Docker", "Private", "172.20.0.1", "Ethernet", "Up", false, "TunnelOrVirtualInterface")]
    public void Discovery_classifies_candidates_without_weakening_private_boundary(string description, string category,
        string ip, string type, string status, bool physical, string? rejection)
    {
        var candidate = Candidate(description, category, ip, type, status, physical);
        Assert.AreEqual(rejection, candidate.Rejection); Assert.AreEqual(rejection is null, candidate.Eligible is not null);
    }

    [DataTestMethod]
    [DataRow("Cloudflare WARP")][DataRow("VPN tunnel")][DataRow("Hyper-V virtual adapter")]
    public async Task Tunnel_rejection_does_not_exclude_underlying_physical_wifi(string tunnel)
    {
        var candidates = new[] { Candidate(), Candidate(tunnel, ip: "10.0.0.2", physical: false) with { Id = "tunnel" } };
        var networks = new Networks { Candidates = candidates, Items = candidates.Where(n => n.Eligible is not null).Select(n => n.Eligible!).ToArray() };
        var listener = new Listener(); var authority = new RemoteAuthority(new Store());
        await using var controller = new RemoteControlController(authority, listener, networks);
        await controller.InitializeAsync(); await controller.ConfigureAsync(true, null, 48721);
        Assert.IsTrue(listener.Running); Assert.AreEqual("wifi", listener.Last!.Id);
    }

    [DataTestMethod]
    [DataRow("Wi-Fi")][DataRow("Ethernet")]
    public async Task Exactly_one_eligible_interface_is_auto_selected(string name)
    {
        var networks = new Networks { Items = [Lan() with { Name = name }] }; var listener = new Listener();
        await using var controller = new RemoteControlController(new RemoteAuthority(new Store()), listener, networks);
        await controller.InitializeAsync(); Assert.AreEqual(Lan().SelectionKey, controller.SuggestedSelection);
        await controller.ConfigureAsync(true, null, 48721); Assert.IsTrue(listener.Running);
        StringAssert.Contains(controller.Status, "Running"); Assert.IsNull(controller.Failure);
    }

    [TestMethod]
    public async Task Public_network_has_exact_reason_and_never_starts_listener()
    {
        var networks = new Networks { Candidates = [Candidate(category: "Public")] }; var listener = new Listener();
        var log = new CaptureLog<RemoteControlController>();
        await using var controller = new RemoteControlController(new RemoteAuthority(new Store()), listener, networks, log);
        await controller.InitializeAsync();
        var failure = await Assert.ThrowsExceptionAsync<RemoteControlException>(() => controller.ConfigureAsync(true, null, 48721));
        Assert.AreEqual("NetworkCategoryPublic", failure.Reason); Assert.AreEqual(failure.Message, controller.Failure!.Message);
        Assert.IsTrue(controller.RequestedEnabled); Assert.IsFalse(listener.Running); Assert.IsNull(controller.Address);
        StringAssert.Contains(controller.NetworkExplanation!, "Public"); StringAssert.Contains(failure.Message, "Windows Settings");
        StringAssert.Contains(string.Join("\n", log.Messages), "configuration_invalid reason=NetworkCategoryPublic");
        await Assert.ThrowsExceptionAsync<RemoteControlException>(() => controller.StartPairingAsync());
    }

    [TestMethod]
    public async Task Empty_or_apipa_only_catalog_reports_no_eligible_address()
    {
        var networks = new Networks(); var listener = new Listener();
        await using var controller = new RemoteControlController(new RemoteAuthority(new Store()), listener, networks);
        await controller.InitializeAsync();
        foreach (var candidates in new IReadOnlyList<RemoteNetworkCandidate>[] { [], [Candidate(ip: "169.254.1.2")] })
        {
            networks.Candidates = candidates;
            var error = await Assert.ThrowsExceptionAsync<RemoteControlException>(() => controller.ConfigureAsync(true, null, 48721));
            Assert.AreEqual("NoEligiblePrivateLanAddress", error.Reason); Assert.IsFalse(listener.Running);
        }
    }

    [TestMethod]
    public async Task Stale_persisted_adapter_does_not_auto_select_another_lan()
    {
        var store = new Store { Preferences = RemotePreferences.Create() with { InterfaceId = "missing", Enabled = true } };
        var listener = new Listener(); var networks = new Networks { Items = [Lan()] };
        await using var controller = new RemoteControlController(new RemoteAuthority(store), listener, networks);
        await controller.InitializeAsync(); Assert.IsNull(controller.SuggestedSelection); Assert.IsFalse(listener.Running);
        Assert.AreEqual("SelectedInterfaceMissing", controller.Failure!.Reason);
        await Assert.ThrowsExceptionAsync<RemoteControlException>(() => controller.RetryAsync(null, 48721));
        await controller.RetryAsync(Lan().SelectionKey, 48721); Assert.IsTrue(listener.Running);
    }

    [TestMethod]
    public async Task Stale_ip_on_same_adapter_is_refreshed_before_enable()
    {
        var listener = new Listener(); var networks = new Networks { Items = [Lan("192.168.50.57")] };
        var authority = new RemoteAuthority(new Store());
        await using var controller = new RemoteControlController(authority, listener, networks); await controller.InitializeAsync();
        await controller.ConfigureAsync(true, Lan().SelectionKey, 48722);
        Assert.AreEqual("http://192.168.50.57:48722", controller.Address); Assert.AreEqual("wifi", authority.Preferences.InterfaceId);
        Assert.AreEqual("192.168.50.57", authority.Preferences.SelectedAddress);
    }

    [DataTestMethod]
    [DataRow(-1)][DataRow(0)][DataRow(80)][DataRow(1023)][DataRow(65536)]
    public async Task Invalid_ports_have_specific_reason_and_off_always_works(int port)
    {
        var listener = new Listener();
        await using var controller = new RemoteControlController(new RemoteAuthority(new Store()), listener, new Networks { Items = [Lan()] });
        await controller.InitializeAsync();
        var error = await Assert.ThrowsExceptionAsync<RemoteControlException>(() => controller.ConfigureAsync(true, null, port));
        Assert.AreEqual("InvalidPort", error.Reason); Assert.IsFalse(listener.Running);
        await controller.ConfigureAsync(false, null, port); Assert.IsFalse(controller.RequestedEnabled); Assert.AreEqual("Off", controller.Status);
    }

    [DataTestMethod]
    [DataRow(SocketError.AddressAlreadyInUse, "PortInUse")][DataRow(SocketError.AccessDenied, "BindAccessDenied")]
    [DataRow(SocketError.AddressNotAvailable, "SelectedAddressUnavailable")][DataRow(SocketError.NetworkDown, "BindFailed")]
    public async Task Wrapped_socket_errors_preserve_reason_without_disclosing_exception_text(SocketError error, string reason)
    {
        var listener = new Listener { StartFailure = new IOException("sensitive implementation text", new SocketException((int)error)) };
        await using var controller = new RemoteControlController(new RemoteAuthority(new Store()), listener, new Networks { Items = [Lan()] });
        await controller.InitializeAsync(); await controller.ConfigureAsync(true, null, 48721);
        Assert.AreEqual(reason, controller.Failure!.Reason); Assert.IsFalse(listener.Running); Assert.IsNull(controller.Address);
        Assert.IsFalse(controller.Status.Contains("sensitive")); Assert.IsFalse(controller.Status.Contains("SocketException"));
        listener.StartFailure = null; await controller.RetryAsync(null, 48721);
        Assert.IsTrue(listener.Running); Assert.IsNull(controller.Failure); Assert.AreEqual(48721, listener.Port);
    }

    [TestMethod]
    public async Task Generic_startup_failure_is_distinct_and_off_rediscovery_does_not_enable()
    {
        var listener = new Listener { StartFailure = new InvalidOperationException("private startup internals") };
        await using var controller = new RemoteControlController(new RemoteAuthority(new Store()), listener, new Networks { Items = [Lan()] });
        await controller.InitializeAsync(); await controller.RetryAsync(null, 48721); Assert.IsFalse(listener.Running);
        await controller.ConfigureAsync(true, null, 48721); Assert.AreEqual("ServerStartupFailed", controller.Failure!.Reason);
        Assert.IsNull(controller.Address); Assert.IsFalse(controller.Status.Contains("private startup internals"));
    }

    [TestMethod]
    public async Task Real_machine_catalog_reports_rejections_and_public_enable_fails_before_bind()
    {
        var log = new CaptureLog<WindowsRemoteNetworkCatalog>(); var catalog = new WindowsRemoteNetworkCatalog(log);
        var eligible = await catalog.GetAsync(); Assert.IsNull(catalog.DiscoveryFailure);
        TestContext.WriteLine(string.Join("\n", log.Messages));
        if (eligible.Count > 0) { TestContext.WriteLine("Private candidates exist; real binding is covered by the Kestrel test."); return; }
        var listener = new Listener();
        await using var controller = new RemoteControlController(new RemoteAuthority(new Store()), listener, catalog);
        await controller.InitializeAsync();
        var error = await Assert.ThrowsExceptionAsync<RemoteControlException>(() => controller.ConfigureAsync(true, null, 48721));
        var expected = catalog.Candidates.Any(n => n.Rejection == "NetworkCategoryPublic") ? "NetworkCategoryPublic" : "NoEligiblePrivateLanAddress";
        Assert.AreEqual(expected, error.Reason); Assert.IsNull(controller.Address); Assert.IsNull(listener.Last);
        TestContext.WriteLine($"Actual enable denied before listener: reason={error.Reason}");
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now=new(2026,10,10,0,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>_now;
        public void Advance(TimeSpan interval)=>_now+=interval;
    }
    private sealed class Store : IRemoteControlStore
    {
        public RemotePreferences? Preferences;public bool ThrowOnSave;
        public Task<RemotePreferences?> LoadAsync(CancellationToken cancellationToken=default)=>Task.FromResult(Preferences);
        public Task SaveAsync(RemotePreferences preferences,CancellationToken cancellationToken=default)
        {if(ThrowOnSave)throw new IOException("fixture");Preferences=preferences;return Task.CompletedTask;}
    }
    private sealed class CaptureLog<T> : ILogger<T>
    {
        public List<string> Messages {get;}=[];
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
        public bool IsEnabled(LogLevel logLevel)=>true;
        public void Log<TState>(LogLevel logLevel,EventId eventId,TState state,Exception? exception,Func<TState,Exception?,string> formatter)=>Messages.Add(formatter(state,exception));
    }
    private sealed class Facade : IRemoteProfileFacade
    {
        public RemoteProfile Profile=new(Guid.NewGuid(),"Laptop",1,false);public int Reads,Applies;public bool Throw;
        public RemoteApplyResult Result=new("success",true,true,false,false,true);
        public Task<RemoteState> ReadAsync(CancellationToken cancellationToken){Reads++;return Task.FromResult(new RemoteState(null,"Custom",[Profile]));}
        public Task<RemoteApplyResult> ApplyAsync(Guid id,CancellationToken cancellationToken){Applies++;if(Throw)throw new InvalidOperationException("C:\\private\\stack");return Task.FromResult(Result);}
    }
    private sealed class Fixture
    {
        public Store Store=new();public Clock Time=new();public Facade Facade=new();public CaptureLog<RemoteAuthority> AuthorityLog=new();public CaptureLog<RemoteServer> ServerLog=new();
        public RemoteAuthority Authority=null!;public RemoteServer Server=null!;
        public string ApplyPath=>"/api/v1/profiles/"+Facade.Profile.Id+"/apply";
        public static async Task<Fixture> Create(Func<string>? accentColor = null)
        {
            var f=new Fixture();f.Authority=new(f.Store,f.Time,f.AuthorityLog);await f.Authority.LoadAsync();await f.Authority.ConfigureAsync(true,"wifi",48721);
            f.Server=new(f.Authority,f.Facade,f.ServerLog,f.Time,accentColor);f.Server.ConfigureTestTransport(Lan(),48721);return f;
        }
        public async Task<PairedCredential> Pair(){var p=await Authority.StartPairingAsync();return(await Authority.PairApprovedAsync(p.Token,null,"Phone","Safari"))!;}
        public async Task<(int Code,string Body,IHeaderDictionary Headers)> PairExchange(string body,
            string origin="http://192.168.50.10:48721", string host="192.168.50.10:48721")
        {
            var pending=await Send("/api/v1/pair","POST",body:body,origin:origin,host:host);
            Assert.AreEqual(202,pending.Code); Assert.IsFalse(pending.Headers.ContainsKey("Set-Cookie"));
            using var json=JsonDocument.Parse(pending.Body);
            var lease=(await Authority.PrepareEchoAsync(json.RootElement.GetProperty("receipt").GetString()!))!.Value;
            Assert.IsTrue(await Authority.ApprovePairingAsync(Authority.PendingApproval!.Id));
            return await Send("/api/v1/pair/claim","POST",body:JsonSerializer.Serialize(new {receipt=json.RootElement.GetProperty("receipt").GetString()}),origin:origin,host:host);
        }
        public async Task<(int Code,string Body,IHeaderDictionary Headers)> Send(string path,string method="GET",string? cookie=null,string? csrf=null,
            string? body=null,string? origin="http://192.168.50.10:48721",string peer="192.168.50.20",string host="192.168.50.10:48721",string contentType="application/json",string scheme="http",string? userAgent=null)
        {
            var context=new DefaultHttpContext();using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();context.RequestServices=services;
            context.Request.Method=method;context.Request.Path=path;context.Request.Scheme=scheme;context.Request.Host=new HostString(host);
            context.Connection.RemoteIpAddress=IPAddress.Parse(peer);context.Response.Body=new MemoryStream();
            if(origin is not null)context.Request.Headers.Origin=origin;
            if(cookie is not null)context.Request.Headers.Cookie=RemoteServer.CookieName+"="+cookie;
            if(csrf is not null)context.Request.Headers["X-DisplayCore-CSRF"]=csrf;
            if(userAgent is not null)context.Request.Headers.UserAgent=userAgent;
            if(body is not null){context.Request.ContentType=contentType;context.Request.Body=new MemoryStream(Encoding.UTF8.GetBytes(body));}
            await Server.HandleAsync(context);context.Response.Body.Position=0;var text=await new StreamReader(context.Response.Body).ReadToEndAsync();
            return(context.Response.StatusCode,text,context.Response.Headers);
        }
    }
    private sealed class Networks : IRemoteNetworkCatalog
    {public IReadOnlyList<RemoteLanInterface> Items=[];public IReadOnlyList<RemoteNetworkCandidate> Candidates { get; set; }=[];public string? DiscoveryFailure { get; set; }public Task<IReadOnlyList<RemoteLanInterface>> GetAsync(CancellationToken cancellationToken=default)=>Task.FromResult(Items);}
    private sealed class CancellationObservingNetworks(Action cancelled) : IRemoteNetworkCatalog
    {
        public Task<IReadOnlyList<RemoteLanInterface>> GetAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.Register(cancelled);
            return Task.FromResult<IReadOnlyList<RemoteLanInterface>>([Lan()]);
        }
    }
    private sealed class Listener : IRemoteListener
    {
        public bool Running {get;private set;}public string? Address=>Running?$"http://{Last!.Address}:{Port}":null;
        public RemoteLanInterface? Last;public int Port;public bool Conflict;public Exception? StartFailure;
        public int Starts, Stops;
        public void DenyNewRequests()=>Running=false;
        public Task StartAsync(RemoteLanInterface network,int port,CancellationToken ct=default){Starts++;Last=network;Port=port;if(Conflict)throw new SocketException((int)SocketError.AddressAlreadyInUse);if(StartFailure is not null)throw StartFailure;Running=true;return Task.CompletedTask;}
        public Task StopAsync(CancellationToken ct=default){Stops++;Running=false;return Task.CompletedTask;}
    }
    private sealed class Profiles : IDisplayProfileService
    {
        public DisplayProfile Profile=new(Guid.NewGuid(),"Laptop",[new(DisplayIdentity.Create(),true,true,new(0,0),new(1920,1080),new(60,1),DisplayOrientation.Landscape)],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow);
        public int Applies;public Task<ProfileApplyResult>? Pending;
        public Task<IReadOnlyList<DisplayProfile>> ListAsync(CancellationToken cancellationToken=default)=>Task.FromResult<IReadOnlyList<DisplayProfile>>([Profile]);
        public Task<DisplayProfile> CaptureAsync(string name,CancellationToken cancellationToken=default)=>throw new NotSupportedException();
        public Task DeleteAsync(Guid id,CancellationToken cancellationToken=default)=>throw new NotSupportedException();
        public Task<ProfileApplyResult> ApplyAsync(Guid id,CancellationToken cancellationToken=default){Applies++;return Pending??Task.FromResult(new ProfileApplyResult(ProfileApplyStatus.Applied,[],true,FinalTopologyVerified:true));}
    }
    private sealed class Displays(DisplayProfileTarget target) : IDisplayProvider
    {
        public RefreshRate Rate=target.RefreshRate;public bool Trusted=true;
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken=default)=>Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow,[new DisplayEntry(
            new(1,"Name is not identity","private Windows ID",true,true,target.Resolution,Rate,target.Position,target.Orientation,DisplayConnection.Internal,null,null),[])
            {Identity=new(target.DisplayId,IdentityResult.Matched,Trusted?IdentityConfidence.Exact:IdentityConfidence.Ambiguous,"fixture",[])}],[]));
    }
}
