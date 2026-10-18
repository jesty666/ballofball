using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
using System.Runtime.InteropServices;
#endif

namespace Ball.Runtime
{
    [Serializable] public sealed class SavedBusinessSession
    { public string refreshToken; public long refreshExpiresAt; }

    public interface IBusinessSessionStore
    {
        bool TryLoad(string normalizedEndpoint, out SavedBusinessSession session);
        void Save(string normalizedEndpoint, SavedBusinessSession session);
        void Delete(string normalizedEndpoint);
    }

    internal interface IBusinessSessionSlotProbe
    { bool HasSlot(string normalizedEndpoint); }

    public enum TrustedAliasCopyResult
    { Copied, ExistingDestination, NoSavedSession, DestinationLoggedOut, StorageUnavailable }

    // Persistence is deliberately opt-in at the BusinessClient constructor.
    // Profile/smoke clients keep using the ordinary, non-persistent constructor.
    public static class BusinessSessionStore
    {
        public static IBusinessSessionStore CreateDefault()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return new GuardedSessionStore(new AndroidSessionStore());
#elif UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            return new GuardedSessionStore(new MacSessionStore());
#else
            return new MemoryBusinessSessionStore();
#endif
        }
        // The caller must authorize this exact alias as the same deployment.
        // This helper neither discovers trusted origins nor commits preferences.
        public static TrustedAliasCopyResult CopyTrustedAlias(IBusinessSessionStore store, string source, string destination)
        {
            var guarded = store as GuardedSessionStore;
            if (guarded == null) return TrustedAliasCopyResult.StorageUnavailable;
            return guarded.CopyTrustedAlias(source, destination);
        }
        internal static string EndpointKey(string endpoint)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(endpoint))).Replace("-", "").ToLowerInvariant();
        }
        internal static byte[] Encode(SavedBusinessSession session) => Encoding.UTF8.GetBytes(JsonUtility.ToJson(session));
        internal static SavedBusinessSession Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > 4096) return null;
            var session = JsonUtility.FromJson<SavedBusinessSession>(Encoding.UTF8.GetString(bytes));
            return session != null && !string.IsNullOrEmpty(session.refreshToken) && session.refreshToken.Length <= 512 ? session : null;
        }
    }

    public sealed class MemoryBusinessSessionStore : IBusinessSessionStore, IBusinessSessionSlotProbe
    {
        private readonly Dictionary<string, SavedBusinessSession> sessions = new Dictionary<string, SavedBusinessSession>();
        public bool TryLoad(string endpoint, out SavedBusinessSession session)
        {
            SavedBusinessSession found;
            if (!sessions.TryGetValue(endpoint, out found)) { session = null; return false; }
            session = new SavedBusinessSession { refreshToken = found.refreshToken, refreshExpiresAt = found.refreshExpiresAt }; return true;
        }
        public void Save(string endpoint, SavedBusinessSession session)
        { sessions[endpoint] = new SavedBusinessSession { refreshToken = session.refreshToken, refreshExpiresAt = session.refreshExpiresAt }; }
        public void Delete(string endpoint) { sessions.Remove(endpoint); }
        bool IBusinessSessionSlotProbe.HasSlot(string endpoint) { return sessions.ContainsKey(endpoint); }
    }

    // A nonsecret durable logout tombstone also prevents alias migration from
    // silently restoring a deliberately logged-out destination. Explicit login
    // Save is the only operation that clears it, even when deletion succeeds.
    internal sealed class GuardedSessionStore : IBusinessSessionStore
    {
        private readonly IBusinessSessionStore inner;
        private static readonly HashSet<string> blocked = new HashSet<string>();
        private static readonly object gate = new object();
        public GuardedSessionStore(IBusinessSessionStore inner) { this.inner = inner; }
        private static string GuardPath(string endpoint)
        {
            string root = Application.persistentDataPath;
#if UNITY_ANDROID && !UNITY_EDITOR
            using (var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = unity.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var context = activity.Call<AndroidJavaObject>("getApplicationContext"))
            using (var directory = context.Call<AndroidJavaObject>("getNoBackupFilesDir"))
                root = directory.Call<string>("getAbsolutePath");
#endif
            return Path.Combine(root, "session-logout-guards", BusinessSessionStore.EndpointKey(endpoint) + ".blocked");
        }
        private static void Unblock(string endpoint)
        { string path = GuardPath(endpoint); if (File.Exists(path)) File.Delete(path); blocked.Remove(endpoint); }
        private static bool IsBlocked(string endpoint)
        { return blocked.Contains(endpoint) || File.Exists(GuardPath(endpoint)); }
        public bool TryLoad(string endpoint, out SavedBusinessSession session)
        {
            lock (gate)
            {
                session = null;
                if (IsBlocked(endpoint)) return false;
                return inner.TryLoad(endpoint, out session);
            }
        }
        public void Save(string endpoint, SavedBusinessSession session)
        { lock (gate) { inner.Save(endpoint, session); Unblock(endpoint); } }
        public void Delete(string endpoint)
        {
            lock (gate)
            {
                blocked.Add(endpoint);
                try { string path = GuardPath(endpoint); Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, ""); }
                catch (Exception) { /* In-memory guard still prevents restore during this process. */ }
                inner.Delete(endpoint);
            }
        }
        internal TrustedAliasCopyResult CopyTrustedAlias(string source, string destination)
        {
            string from, to;
            if (!ServerEndpointPolicy.TryNormalize(source, out from) || !ServerEndpointPolicy.TryNormalize(destination, out to))
                return TrustedAliasCopyResult.StorageUnavailable;
            // No IO, logout changes or writes are needed for an identical key.
            if (string.Equals(from, to, StringComparison.Ordinal)) return TrustedAliasCopyResult.ExistingDestination;
            lock (gate)
            {
                try
                {
                    if (IsBlocked(to)) return TrustedAliasCopyResult.DestinationLoggedOut;
                    var probe = inner as IBusinessSessionSlotProbe;
                    if (probe == null) return TrustedAliasCopyResult.StorageUnavailable;
                    // Probe existence without decoding: an unreadable existing
                    // slot must not be deleted or mistaken for an absent slot.
                    if (probe.HasSlot(to)) return TrustedAliasCopyResult.ExistingDestination;
                    if (IsBlocked(from)) return TrustedAliasCopyResult.NoSavedSession;
                    if (!probe.HasSlot(from)) return TrustedAliasCopyResult.NoSavedSession;
                    SavedBusinessSession saved;
                    if (!TryLoad(from, out saved))
                        return IsBlocked(from) ? TrustedAliasCopyResult.NoSavedSession : TrustedAliasCopyResult.StorageUnavailable;
                    if (saved == null || string.IsNullOrEmpty(saved.refreshToken) || saved.refreshToken.Length > 512)
                        return TrustedAliasCopyResult.StorageUnavailable;
                    if (saved.refreshExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return TrustedAliasCopyResult.NoSavedSession;
                    if (IsBlocked(from)) return TrustedAliasCopyResult.NoSavedSession;
                    string expectedToken = saved.refreshToken;
                    long expectedExpiry = saved.refreshExpiresAt;
                    var copy = new SavedBusinessSession { refreshToken = expectedToken, refreshExpiresAt = expectedExpiry };
                    if (IsBlocked(to)) return TrustedAliasCopyResult.DestinationLoggedOut;
                    if (probe.HasSlot(to)) return TrustedAliasCopyResult.ExistingDestination;
                    // Intentionally bypass Save's explicit-login Unblock, while
                    // still using each platform's destination-specific encoding.
                    inner.Save(to, copy);
                    if (IsBlocked(to)) return TrustedAliasCopyResult.DestinationLoggedOut;
                    SavedBusinessSession verified;
                    bool matches = inner.TryLoad(to, out verified) && verified != null &&
                        string.Equals(expectedToken, verified.refreshToken, StringComparison.Ordinal) &&
                        expectedExpiry == verified.refreshExpiresAt;
                    if (IsBlocked(to)) return TrustedAliasCopyResult.DestinationLoggedOut;
                    return matches ? TrustedAliasCopyResult.Copied : TrustedAliasCopyResult.StorageUnavailable;
                }
                catch (Exception)
                {
                    // Preserve the source and any logout guard, and never expose
                    // keychain/crypto exceptions that may contain credential data.
                    try { if (IsBlocked(to)) return TrustedAliasCopyResult.DestinationLoggedOut; } catch (Exception) { }
                    return TrustedAliasCopyResult.StorageUnavailable;
                }
            }
        }
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    internal sealed class AndroidSessionStore : IBusinessSessionStore, IBusinessSessionSlotProbe
    {
        private const string Alias = "org.cellgarden.business-session.v1";
        private string FilePath(string endpoint)
        {
            // Unity persistentDataPath can be external storage on Android.
            // Keep even the authenticated ciphertext in internal, non-backed-up app files.
            using (var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = unity.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var context = activity.Call<AndroidJavaObject>("getApplicationContext"))
            using (var directory = context.Call<AndroidJavaObject>("getNoBackupFilesDir"))
                return Path.Combine(directory.Call<string>("getAbsolutePath"), "sessions", BusinessSessionStore.EndpointKey(endpoint) + ".bin");
        }
        bool IBusinessSessionSlotProbe.HasSlot(string endpoint) { return File.Exists(FilePath(endpoint)); }
        private static AndroidJavaObject Key(bool create)
        {
            using (var type = new AndroidJavaClass("java.security.KeyStore"))
            using (var store = type.CallStatic<AndroidJavaObject>("getInstance", "AndroidKeyStore"))
            {
                store.Call("load", (object)null);
                if (!store.Call<bool>("containsAlias", Alias))
                {
                    if (!create) return null;
                    using (var builder = new AndroidJavaObject("android.security.keystore.KeyGenParameterSpec$Builder", Alias, 3))
                    using (var generatorType = new AndroidJavaClass("javax.crypto.KeyGenerator"))
                    using (var generator = generatorType.CallStatic<AndroidJavaObject>("getInstance", "AES", "AndroidKeyStore"))
                    {
                        using (builder.Call<AndroidJavaObject>("setBlockModes", (object)new[] { "GCM" })) { }
                        using (builder.Call<AndroidJavaObject>("setEncryptionPaddings", (object)new[] { "NoPadding" })) { }
                        using (builder.Call<AndroidJavaObject>("setRandomizedEncryptionRequired", true)) { }
                        using (var spec = builder.Call<AndroidJavaObject>("build")) generator.Call("init", spec);
                        using (generator.Call<AndroidJavaObject>("generateKey")) { }
                    }
                }
                return store.Call<AndroidJavaObject>("getKey", Alias, (object)null);
            }
        }
        public bool TryLoad(string endpoint, out SavedBusinessSession session)
        {
            session = null;
            try
            {
                string path = FilePath(endpoint); if (!File.Exists(path)) return false;
                byte[] encoded = File.ReadAllBytes(path);
                if (encoded.Length < 30 || encoded.Length > 8192 || encoded[0] != 1 || encoded[1] != 12) { Delete(endpoint); return false; }
                byte[] iv = new byte[12], encrypted = new byte[encoded.Length - 14];
                Buffer.BlockCopy(encoded, 2, iv, 0, iv.Length); Buffer.BlockCopy(encoded, 14, encrypted, 0, encrypted.Length);
                using (var key = Key(false))
                {
                    if (key == null) { Delete(endpoint); return false; }
                    using (var cipherType = new AndroidJavaClass("javax.crypto.Cipher"))
                    using (var cipher = cipherType.CallStatic<AndroidJavaObject>("getInstance", "AES/GCM/NoPadding"))
                    using (var spec = new AndroidJavaObject("javax.crypto.spec.GCMParameterSpec", 128, iv))
                    {
                        cipher.Call("init", 2, key, spec);
                        cipher.Call("updateAAD", Encoding.UTF8.GetBytes(endpoint));
                        session = BusinessSessionStore.Decode(cipher.Call<byte[]>("doFinal", encrypted));
                    }
                }
                if (session == null) Delete(endpoint);
                return session != null;
            }
            catch (Exception) { return false; }
        }
        public void Save(string endpoint, SavedBusinessSession session)
        {
            using (var key = Key(true))
            using (var cipherType = new AndroidJavaClass("javax.crypto.Cipher"))
            using (var cipher = cipherType.CallStatic<AndroidJavaObject>("getInstance", "AES/GCM/NoPadding"))
            {
                cipher.Call("init", 1, key);
                cipher.Call("updateAAD", Encoding.UTF8.GetBytes(endpoint));
                byte[] encrypted = cipher.Call<byte[]>("doFinal", BusinessSessionStore.Encode(session));
                byte[] iv = cipher.Call<byte[]>("getIV");
                if (iv.Length != 12) throw new InvalidOperationException("Unexpected secure-session IV");
                byte[] encoded = new byte[14 + encrypted.Length]; encoded[0] = 1; encoded[1] = 12;
                Buffer.BlockCopy(iv, 0, encoded, 2, 12); Buffer.BlockCopy(encrypted, 0, encoded, 14, encrypted.Length);
                string path = FilePath(endpoint), temporary = path + ".tmp";
                Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllBytes(temporary, encoded);
                try { if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path); }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }
        public void Delete(string endpoint)
        { string path = FilePath(endpoint); if (File.Exists(path)) File.Delete(path); if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp"); }
    }
#endif

#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
    internal sealed class MacSessionStore : IBusinessSessionStore, IBusinessSessionSlotProbe
    {
        private const string Security = "/System/Library/Frameworks/Security.framework/Security";
        private const string Core = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const string SystemLibrary = "/usr/lib/libSystem.B.dylib";
        private const string Service = "org.cellgarden.business-session.v1";
        [DllImport(Security)] private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);
        [DllImport(Security)] private static extern int SecItemAdd(IntPtr attributes, IntPtr result);
        [DllImport(Security)] private static extern int SecItemUpdate(IntPtr query, IntPtr attributes);
        [DllImport(Security)] private static extern int SecItemDelete(IntPtr query);
        [DllImport(Core)] private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string value, uint encoding);
        [DllImport(Core)] private static extern IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr[] keys, IntPtr[] values, long count, IntPtr keyCallbacks, IntPtr valueCallbacks);
        [DllImport(Core)] private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, long length);
        [DllImport(Core)] private static extern long CFDataGetLength(IntPtr data);
        [DllImport(Core)] private static extern IntPtr CFDataGetBytePtr(IntPtr data);
        [DllImport(Core)] private static extern void CFRelease(IntPtr value);
        [DllImport(SystemLibrary)] private static extern IntPtr dlopen(string path, int mode);
        [DllImport(SystemLibrary)] private static extern IntPtr dlsym(IntPtr handle, string name);
        private static readonly IntPtr securityHandle = dlopen(Security, 2), coreHandle = dlopen(Core, 2);
        private static IntPtr Constant(string name)
        {
            IntPtr handle = name.StartsWith("kSec", StringComparison.Ordinal) ? securityHandle : coreHandle;
            if (handle == IntPtr.Zero) throw new InvalidOperationException("Secure session storage unavailable");
            IntPtr address = dlsym(handle, name);
            if (address == IntPtr.Zero) throw new InvalidOperationException("Secure session storage unavailable");
            return Marshal.ReadIntPtr(address);
        }
        private sealed class Dictionary : IDisposable
        {
            private readonly List<IntPtr> keys = new List<IntPtr>(), values = new List<IntPtr>(), owned = new List<IntPtr>();
            private IntPtr value;
            public Dictionary Add(string key, IntPtr item) { keys.Add(Constant(key)); values.Add(item); return this; }
            public Dictionary AddString(string key, string item)
            { var text = CFStringCreateWithCString(IntPtr.Zero, item, 0x08000100); owned.Add(text); return Add(key, text); }
            public Dictionary AddData(string key, byte[] item)
            { var data = CFDataCreate(IntPtr.Zero, item, item.Length); owned.Add(data); return Add(key, data); }
            public IntPtr Value
            {
                get
                {
                    if (value == IntPtr.Zero) value = CFDictionaryCreate(IntPtr.Zero, keys.ToArray(), values.ToArray(), keys.Count,
                        dlsym(coreHandle, "kCFTypeDictionaryKeyCallBacks"), dlsym(coreHandle, "kCFTypeDictionaryValueCallBacks"));
                    return value;
                }
            }
            public void Dispose() { if (value != IntPtr.Zero) CFRelease(value); foreach (var item in owned) CFRelease(item); }
        }
        private static Dictionary Query(string endpoint) => new Dictionary().Add("kSecClass", Constant("kSecClassGenericPassword"))
            .AddString("kSecAttrService", Service).AddString("kSecAttrAccount", BusinessSessionStore.EndpointKey(endpoint));
        bool IBusinessSessionSlotProbe.HasSlot(string endpoint)
        {
            IntPtr result = IntPtr.Zero;
            try
            {
                using (var query = Query(endpoint).Add("kSecMatchLimit", Constant("kSecMatchLimitOne")))
                {
                    int status = SecItemCopyMatching(query.Value, out result);
                    if (status == 0) return true;
                    if (status == -25300) return false;
                    throw new InvalidOperationException("Secure session storage unavailable");
                }
            }
            finally { if (result != IntPtr.Zero) CFRelease(result); }
        }
        public bool TryLoad(string endpoint, out SavedBusinessSession session)
        {
            session = null; IntPtr result = IntPtr.Zero;
            try
            {
                using (var query = Query(endpoint).Add("kSecReturnData", Constant("kCFBooleanTrue")).Add("kSecMatchLimit", Constant("kSecMatchLimitOne")))
                {
                    int status = SecItemCopyMatching(query.Value, out result);
                    if (status != 0) return false;
                    long length = CFDataGetLength(result); if (length <= 0 || length > 4096) return false;
                    var bytes = new byte[(int)length]; Marshal.Copy(CFDataGetBytePtr(result), bytes, 0, bytes.Length);
                    session = BusinessSessionStore.Decode(bytes); return session != null;
                }
            }
            catch (Exception) { return false; }
            finally { if (result != IntPtr.Zero) CFRelease(result); }
        }
        public void Save(string endpoint, SavedBusinessSession session)
        {
            byte[] bytes = BusinessSessionStore.Encode(session);
            using (var query = Query(endpoint))
            using (var update = new Dictionary().AddData("kSecValueData", bytes))
            {
                int status = SecItemUpdate(query.Value, update.Value);
                if (status == -25300)
                { using (var add = Query(endpoint).AddData("kSecValueData", bytes)) status = SecItemAdd(add.Value, IntPtr.Zero); }
                if (status != 0) throw new InvalidOperationException("Secure session storage unavailable");
            }
        }
        public void Delete(string endpoint)
        { using (var query = Query(endpoint)) { int status = SecItemDelete(query.Value); if (status != 0 && status != -25300) throw new InvalidOperationException("Secure session storage unavailable"); } }
    }
#endif
}
