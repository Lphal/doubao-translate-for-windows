using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using DoubaoTranslate.Native;
using DoubaoTranslateCore;
using Microsoft.Web.WebView2.Core;

namespace DoubaoTranslate;

/// <summary>
/// 登录态仓库。登录页使用 WebView2（对应 Mac 版 WKWebsiteDataStore.default().httpCookieStore），
/// 但 WebView2 只在打开登录页时创建，登录页关掉就销毁，不在启动时常驻。
/// 为了让翻译请求在 WebView2 关闭后仍能带上 Cookie，这里维护一份 DPAPI 加密的本地 Cookie 缓存：
/// 登录期间从 WebView2 同步，翻译请求的 Set-Cookie 也写回缓存，下次打开登录页时再灌回 WebView2。
/// 所有成员都必须在 UI 线程上调用。
/// </summary>
public sealed class WebView2CookieStore : IDisposable
{
    /// <summary>创建 WebView2 环境长时间不结束时不再等待，避免登录页一直卡在初始化。</summary>
    private static readonly TimeSpan InitializationTimeout = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions StateJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string userDataFolder;

    private readonly string statePath;

    private readonly object gate = new();

    private List<StoredCookie> cookies = new();

    private bool pendingLogout;

    private string? userAgent;

    private CoreWebView2Environment? environment;

    private Task<CoreWebView2Environment>? environmentTask;

    private CoreWebView2CookieManager? liveCookieManager;

    private bool disposed;

    public WebView2CookieStore(string userDataFolder, string statePath)
    {
        this.userDataFolder = userDataFolder;
        this.statePath = statePath;
        Load();
    }

    public string UserDataFolder => userDataFolder;

    /// <summary>与登录页一致的 User-Agent；WebView2 尚未就绪时为 null（调用方回退到内置常量）。</summary>
    public string? UserAgent
    {
        get => userAgent;
        set => userAgent = string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>
    /// 打开登录页时调用：创建（或复用）WebView2 环境。这是整个应用唯一会启动 WebView2 的入口。
    /// 创建失败后下一次调用会重新尝试。
    /// </summary>
    public async Task<CoreWebView2Environment> EnsureEnvironmentAsync()
    {
        if (disposed) throw new ObjectDisposedException(GetType().FullName);
        if (environmentTask is null || environmentTask.IsFaulted || environmentTask.IsCanceled)
        {
            environmentTask = CreateEnvironmentAsync();
        }

        var task = environmentTask;
        var finished = await Task.WhenAny(task, Task.Delay(InitializationTimeout));
        if (finished != task)
        {
            throw TranslationAPIError.NotReady();
        }

        try
        {
            return await task;
        }
        catch
        {
            environment = null;
            environmentTask = null;
            throw;
        }
    }

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        // 上一个登录会话的浏览器进程可能还没完全退出，用户数据目录会短暂被占用；稍后重试。
        Exception? lastError = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(400);
            }
            try
            {
                var created = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
                environment = created;
                return created;
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                lastError = error;
            }
        }
        throw lastError ?? new InvalidOperationException("创建 WebView2 环境失败");
    }

    /// <summary>登录页的 WebView2 就绪后调用，把登录页与本地缓存里的 Cookie 合并成一份。</summary>
    public async Task AttachAsync(CoreWebView2CookieManager manager)
    {
        if (disposed) throw new ObjectDisposedException(GetType().FullName);
        liveCookieManager = manager;
        try
        {
            bool logoutPending;
            List<StoredCookie> snapshot;
            lock (gate)
            {
                logoutPending = pendingLogout;
                snapshot = cookies.ToList();
            }

            if (logoutPending)
            {
                await DeleteDoubaoCookiesFromManagerAsync(manager);
                lock (gate)
                {
                    pendingLogout = false;
                }
                Save();
                return;
            }

            // 用缓存覆盖 WebView2 里的旧 Cookie：缓存在应用运行期间会跟随接口响应更新，
            // 比上次关闭登录页时 WebView2 落盘的那份更新。
            var now = DateTimeOffset.UtcNow;
            foreach (var item in snapshot)
            {
                if (item.ExpiresUtc is { } expiry && expiry <= now)
                {
                    continue;
                }
                var cookie = CreateManagerCookie(manager, item);
                manager.AddOrUpdateCookie(cookie);
            }
        }
        catch (Exception error)
        {
            AppLog.Error("同步登录 Cookie 到 WebView2 失败", error);
        }
    }

    /// <summary>登录页关闭前调用：此时 WebView2 还活着，可以读全量 Cookie。</summary>
    public async Task PersistAllCookiesAsync()
    {
        var manager = liveCookieManager;
        if (manager is null)
        {
            return;
        }

        try
        {
            var live = await manager.GetCookiesAsync(null);
            var stored = live
                .Where(cookie => IsDoubaoDomain(cookie.Domain))
                .Select(ToStoredCookie)
                .Where(cookie => cookie is not null)
                .Cast<StoredCookie>()
                .ToList();

            lock (gate)
            {
                cookies.RemoveAll(cookie => IsDoubaoDomain(cookie.Domain));
                cookies.AddRange(stored);
            }
            Save();
        }
        catch (Exception error)
        {
            AppLog.Error("读取登录 Cookie 失败", error);
        }
    }

    /// <summary>登录页销毁后调用：丢掉活动的 CookieManager 与环境，浏览器进程随之退出。</summary>
    public void Release()
    {
        liveCookieManager = null;
        environment = null;
        environmentTask = null;
        userAgent = null;
    }

    /// <summary>
    /// 按 Chromium 的规则取出适用于该请求的 Cookie，拼成请求头（对应 HTTPCookie.requestHeaderFields）。
    /// WebView2 未打开时直接使用本地缓存，不会为了读 Cookie 启动 WebView2。
    /// </summary>
    public async Task<string?> BuildCookieHeaderAsync(Uri requestUri)
    {
        var manager = liveCookieManager;
        if (manager is not null)
        {
            try
            {
                var live = await manager.GetCookiesAsync(requestUri.AbsoluteUri);
                var stored = live
                    .Select(ToStoredCookie)
                    .Where(cookie => cookie is not null)
                    .Cast<StoredCookie>()
                    .ToList();
                if (stored.Count > 0)
                {
                    lock (gate)
                    {
                        foreach (var cookie in stored)
                        {
                            Upsert(cookie);
                        }
                    }
                    Save();
                }
                return JoinCookies(live.Select(cookie => (cookie.Name, cookie.Value)));
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                // WebView2 进程被结束时回退到本地缓存，翻译不因此中断。
                AppLog.Error("从 WebView2 读取 Cookie 失败", error);
            }
        }

        List<StoredCookie> matching;
        lock (gate)
        {
            matching = cookies.Where(cookie => cookie.Matches(requestUri)).ToList();
        }
        return JoinCookies(matching.Select(cookie => (cookie.Name, cookie.Value)));
    }

    /// <summary>把原生请求响应里的 Set-Cookie 写回缓存（以及打开着的登录页），避免登录续期后的 Cookie 丢失。</summary>
    public Task StoreSetCookiesAsync(IEnumerable<string> setCookieHeaders, string requestHost)
    {
        var manager = liveCookieManager;
        lock (gate)
        {
            foreach (var header in setCookieHeaders)
            {
                var cookie = ParseSetCookie(header, requestHost);
                if (cookie is null)
                {
                    continue;
                }
                if (cookie.ExpiresUtc is { } expiry && expiry <= DateTimeOffset.UtcNow)
                {
                    cookies.RemoveAll(existing => existing.MatchesIdentity(cookie));
                    if (manager is not null)
                    {
                        TryDeleteManagerCookie(manager, cookie);
                    }
                }
                else
                {
                    Upsert(cookie);
                    if (manager is not null)
                    {
                        try
                        {
                            manager.AddOrUpdateCookie(CreateManagerCookie(manager, cookie));
                        }
                        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
                        {
                            // 登录页刚好在关闭时忽略写回，缓存仍然保留这份 Cookie。
                        }
                    }
                }
            }
        }
        Save();
        return Task.CompletedTask;
    }

    /// <summary>退出登录：删除 doubao.com 及其子域名下的全部 Cookie。</summary>
    public async Task DeleteDoubaoCookiesAsync()
    {
        if (disposed) throw new ObjectDisposedException(GetType().FullName);
        var manager = liveCookieManager;
        lock (gate)
        {
            cookies.RemoveAll(cookie => IsDoubaoDomain(cookie.Domain));
            // 登录页没打开时，WebView2 的配置目录里可能还留着旧 Cookie；
            // 下次打开登录页时先清掉，避免刚退出登录又自动登进去。
            pendingLogout = true;
        }

        if (manager is not null)
        {
            try
            {
                await DeleteDoubaoCookiesFromManagerAsync(manager);
                lock (gate)
                {
                    pendingLogout = false;
                }
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                AppLog.Error("删除 WebView2 Cookie 失败", error);
            }
        }
        Save();
    }

    private async Task DeleteDoubaoCookiesFromManagerAsync(CoreWebView2CookieManager manager)
    {
        var live = await manager.GetCookiesAsync(null);
        foreach (var cookie in live)
        {
            if (IsDoubaoDomain(cookie.Domain))
            {
                manager.DeleteCookie(cookie);
            }
        }
    }

    private void TryDeleteManagerCookie(CoreWebView2CookieManager manager, StoredCookie cookie)
    {
        try
        {
            var managerCookie = manager.CreateCookie(cookie.Name, cookie.Value, cookie.Domain, cookie.Path);
            manager.DeleteCookie(managerCookie);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
        }
    }

    private static CoreWebView2Cookie CreateManagerCookie(CoreWebView2CookieManager manager, StoredCookie item)
    {
        var cookie = manager.CreateCookie(item.Name, item.Value, item.Domain, item.Path);
        cookie.IsSecure = item.Secure;
        cookie.IsHttpOnly = item.HttpOnly;
        cookie.SameSite = (CoreWebView2CookieSameSiteKind)item.SameSite;
        if (item.ExpiresUtc is { } expiry)
        {
            cookie.Expires = expiry.LocalDateTime;
        }
        return cookie;
    }

    private static StoredCookie? ToStoredCookie(CoreWebView2Cookie cookie)
    {
        if (string.IsNullOrEmpty(cookie.Name))
        {
            return null;
        }
        return new StoredCookie
        {
            Name = cookie.Name,
            Value = cookie.Value,
            Domain = cookie.Domain,
            Path = cookie.Path,
            Secure = cookie.IsSecure,
            HttpOnly = cookie.IsHttpOnly,
            SameSite = (int)cookie.SameSite,
            ExpiresUtc = cookie.IsSession ? null : new DateTimeOffset(cookie.Expires.ToUniversalTime()),
        };
    }

    private static string? JoinCookies(IEnumerable<(string Name, string Value)> values)
    {
        var parts = values
            .Where(pair => !string.IsNullOrEmpty(pair.Name))
            .Select(pair => $"{pair.Name}={pair.Value}")
            .ToList();
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static StoredCookie? ParseSetCookie(string header, string requestHost)
    {
        var segments = header.Split(';');
        var separator = segments[0].IndexOf('=');
        if (separator <= 0)
        {
            return null;
        }

        var name = segments[0][..separator].Trim();
        var value = segments[0][(separator + 1)..].Trim();
        if (name.Length == 0)
        {
            return null;
        }
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1];
        }

        string? domain = null;
        var path = "/";
        double? expires = null;
        int? maxAge = null;
        var secure = false;
        var httpOnly = false;
        var sameSite = CoreWebView2CookieSameSiteKind.None;

        foreach (var segment in segments.Skip(1))
        {
            var index = segment.IndexOf('=');
            var key = (index < 0 ? segment : segment[..index]).Trim();
            var attribute = index < 0 ? "" : segment[(index + 1)..].Trim();
            switch (key.ToLowerInvariant())
            {
                case "domain":
                    {
                        var domainValue = attribute.TrimStart('.');
                        var isSubdomain = requestHost.EndsWith("." + domainValue, StringComparison.OrdinalIgnoreCase);
                        if (domainValue.Length > 0 &&
                            (string.Equals(requestHost, domainValue, StringComparison.OrdinalIgnoreCase) || isSubdomain))
                        {
                            domain = "." + domainValue;
                        }
                        break;
                    }
                case "path":
                    if (attribute.StartsWith("/", StringComparison.Ordinal))
                    {
                        path = attribute;
                    }
                    break;
                case "expires":
                    if (DateTimeOffset.TryParse(
                            attribute,
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
                            out var parsed))
                    {
                        expires = parsed.ToUnixTimeSeconds();
                    }
                    break;
                case "max-age":
                    if (int.TryParse(attribute, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds))
                    {
                        maxAge = seconds;
                    }
                    break;
                case "secure":
                    secure = true;
                    break;
                case "httponly":
                    httpOnly = true;
                    break;
                case "samesite":
                    sameSite = attribute.ToLowerInvariant() switch
                    {
                        "strict" => CoreWebView2CookieSameSiteKind.Strict,
                        "lax" => CoreWebView2CookieSameSiteKind.Lax,
                        _ => CoreWebView2CookieSameSiteKind.None,
                    };
                    break;
            }
        }

        // Max-Age 优先于 Expires。
        if (maxAge is int secondsFromNow)
        {
            expires = DateTimeOffset.UtcNow.AddSeconds(secondsFromNow).ToUnixTimeSeconds();
        }

        return new StoredCookie
        {
            Name = name,
            Value = value,
            Domain = domain ?? requestHost,
            Path = path,
            Secure = secure,
            HttpOnly = httpOnly,
            SameSite = (int)sameSite,
            ExpiresUtc = expires is double unixTime
                ? DateTimeOffset.FromUnixTimeSeconds((long)unixTime)
                : null,
        };
    }

    private void Upsert(StoredCookie cookie)
    {
        var index = cookies.FindIndex(existing => existing.MatchesIdentity(cookie));
        if (index >= 0)
        {
            cookies[index] = cookie;
        }
        else
        {
            cookies.Add(cookie);
        }
    }

    private static bool IsDoubaoDomain(string domain)
    {
        var bare = domain.TrimStart('.');
        return string.Equals(bare, "doubao.com", StringComparison.OrdinalIgnoreCase) ||
               bare.EndsWith(".doubao.com", StringComparison.OrdinalIgnoreCase);
    }

    private void Load()
    {
        if (!File.Exists(statePath))
        {
            return;
        }

        try
        {
            var protectedBytes = File.ReadAllBytes(statePath);
            var bytes = ProtectedData.Unprotect(protectedBytes);
            if (bytes is null)
            {
                return;
            }
            var state = JsonSerializer.Deserialize<CookieState>(bytes, StateJsonOptions);
            if (state is null)
            {
                return;
            }
            cookies = state.Cookies ?? new List<StoredCookie>();
            pendingLogout = state.PendingLogout;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // 缓存损坏或换用户后无法解密：当作没有登录态，下次登录会重新生成。
            cookies = new List<StoredCookie>();
            pendingLogout = false;
        }
    }

    private void Save()
    {
        if (disposed || string.IsNullOrEmpty(statePath))
        {
            return;
        }

        try
        {
            CookieState state;
            lock (gate)
            {
                state = new CookieState
                {
                    Cookies = cookies.ToList(),
                    PendingLogout = pendingLogout,
                };
            }
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state, StateJsonOptions);
            var protectedBytes = ProtectedData.Protect(bytes);
            if (protectedBytes is null)
            {
                return;
            }
            var directory = Path.GetDirectoryName(statePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            var temporaryPath = statePath + ".tmp";
            File.WriteAllBytes(temporaryPath, protectedBytes);
            if (File.Exists(statePath)) File.Replace(temporaryPath, statePath, null); else File.Move(temporaryPath, statePath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("保存登录状态失败", error);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        Release();
    }

    private sealed class CookieState
    {
        public List<StoredCookie>? Cookies { get; set; }

        public bool PendingLogout { get; set; }
    }

    private sealed class StoredCookie
    {
        public string Name { get; set; } = string.Empty;

        public string Value { get; set; } = string.Empty;

        public string Domain { get; set; } = string.Empty;

        public string Path { get; set; } = "/";

        public bool Secure { get; set; }

        public bool HttpOnly { get; set; }

        public int SameSite { get; set; }

        public DateTimeOffset? ExpiresUtc { get; set; }

        public bool MatchesIdentity(StoredCookie other) =>
            string.Equals(Name, other.Name, StringComparison.Ordinal) &&
            string.Equals(Domain, other.Domain, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path, other.Path, StringComparison.Ordinal);

        public bool Matches(Uri uri)
        {
            if (ExpiresUtc is { } expiry && expiry <= DateTimeOffset.UtcNow)
            {
                return false;
            }
            if (Secure && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (!DomainMatches(uri.Host))
            {
                return false;
            }
            return PathMatches(uri.AbsolutePath);
        }

        private bool DomainMatches(string host)
        {
            var bare = Domain.TrimStart('.');
            if (string.Equals(host, bare, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            // WebView2 对域 Cookie 返回带前导点的域名，对 host-only Cookie 不带点。
            return Domain.StartsWith(".", StringComparison.Ordinal) &&
                   host.EndsWith("." + bare, StringComparison.OrdinalIgnoreCase);
        }

        private bool PathMatches(string requestPath)
        {
            if (string.IsNullOrEmpty(Path))
            {
                return true;
            }
            if (string.Equals(requestPath, Path, StringComparison.Ordinal))
            {
                return true;
            }
            return requestPath.StartsWith(Path, StringComparison.Ordinal) &&
                   (Path.EndsWith("/", StringComparison.Ordinal) ||
                    requestPath.Length > Path.Length && requestPath[Path.Length] == '/');
        }
    }
}

/// <summary>DPAPI 加解密：本地 Cookie 缓存与 WebView2 一样按当前 Windows 用户加密。</summary>
internal static class ProtectedData
{
    private const uint CryptProtectUiForbidden = 0x1;

    public static byte[]? Protect(byte[] data) => Transform(data, protect: true);

    public static byte[]? Unprotect(byte[] data) => Transform(data, protect: false);

    private static byte[]? Transform(byte[] data, bool protect)
    {
        if (data.Length == 0)
        {
            return null;
        }

        var input = new NativeMethods.DATA_BLOB
        {
            cbData = data.Length,
            pbData = Marshal.AllocHGlobal(data.Length),
        };
        Marshal.Copy(data, 0, input.pbData, data.Length);
        try
        {
            NativeMethods.DATA_BLOB output;
            var success = protect
                ? NativeMethods.CryptProtectData(
                    ref input, "DoubaoTranslate", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output)
                : NativeMethods.CryptUnprotectData(
                    ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output);
            if (!success)
            {
                return null;
            }
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally
            {
                NativeMethods.LocalFree(output.pbData);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(input.pbData);
        }
    }
}
