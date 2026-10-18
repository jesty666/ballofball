#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using UnityEngine;

namespace Ball.Runtime
{
    // Isolated synthetic sessions only. Guard files are created/removed solely
    // through unique migration-UUID.invalid keys owned by this fixture.
    public static class ServerEndpointMigrationChecks
    {
        public static int CheckCount { get; private set; }
        private const string SourceToken = "migration-fixture-source";
        private const string OtherToken = "migration-fixture-other";

        private sealed class FaultStore : IBusinessSessionStore, IBusinessSessionSlotProbe
        {
            internal readonly MemoryBusinessSessionStore Memory = new MemoryBusinessSessionStore();
            internal string Target;
            internal bool ThrowProbe, ThrowSave, ThrowRead, FalseRead, CorruptRead, NoWrite, ThrowDelete, MutateSaveArgument;
            internal bool FalseSourceRead, NullSourceRead, InvalidSourceRead;
            internal Action<string> AfterSave, AfterProbe, AfterRead;
            internal int Writes, TargetReads, Deletes;
            public bool TryLoad(string endpoint, out SavedBusinessSession session)
            {
                if (endpoint == Target)
                {
                    TargetReads++;
                    if (ThrowRead) throw new InvalidOperationException("synthetic_read_denied");
                    if (FalseRead) { session = null; return false; }
                }
                else if (FalseSourceRead) { session = null; return false; }
                bool found = Memory.TryLoad(endpoint, out session);
                if (found && endpoint != Target && NullSourceRead) session = null;
                if (found && endpoint != Target && InvalidSourceRead)
                    session = new SavedBusinessSession { refreshToken = "", refreshExpiresAt = long.MaxValue };
                if (found && endpoint == Target && CorruptRead)
                    session = new SavedBusinessSession { refreshToken = OtherToken, refreshExpiresAt = session.refreshExpiresAt };
                if (AfterRead != null) AfterRead(endpoint);
                return found;
            }
            public void Save(string endpoint, SavedBusinessSession session)
            {
                if (ThrowSave) throw new InvalidOperationException("synthetic_write_denied");
                Writes++;
                if (MutateSaveArgument) session.refreshToken = OtherToken;
                if (!NoWrite) Memory.Save(endpoint, session);
                if (AfterSave != null) AfterSave(endpoint);
            }
            public void Delete(string endpoint)
            {
                Deletes++;
                if (ThrowDelete) throw new InvalidOperationException("synthetic_delete_denied");
                Memory.Delete(endpoint);
            }
            bool IBusinessSessionSlotProbe.HasSlot(string endpoint)
            {
                if (ThrowProbe) throw new InvalidOperationException("synthetic_probe_denied");
                bool found = ((IBusinessSessionSlotProbe)Memory).HasSlot(endpoint);
                if (AfterProbe != null) AfterProbe(endpoint);
                return found;
            }
            internal void ClearFaults()
            {
                ThrowProbe = ThrowSave = ThrowRead = FalseRead = CorruptRead = NoWrite = ThrowDelete = MutateSaveArgument = false;
                FalseSourceRead = NullSourceRead = InvalidSourceRead = false;
                AfterSave = AfterProbe = AfterRead = null;
            }
        }

        private sealed class NoProbeStore : IBusinessSessionStore
        {
            private readonly MemoryBusinessSessionStore memory = new MemoryBusinessSessionStore();
            public bool TryLoad(string endpoint, out SavedBusinessSession session) { return memory.TryLoad(endpoint, out session); }
            public void Save(string endpoint, SavedBusinessSession session) { memory.Save(endpoint, session); }
            public void Delete(string endpoint) { memory.Delete(endpoint); }
        }

        private sealed class Fixture : IDisposable
        {
            internal readonly string Source, Target;
            internal readonly FaultStore Inner = new FaultStore();
            internal readonly GuardedSessionStore Guard;
            internal Fixture()
            {
                string origin = "http://migration-" + Guid.NewGuid().ToString("N") + ".invalid";
                Source = origin + "/source"; Target = origin + "/target";
                Inner.Target = Target; Guard = new GuardedSessionStore(Inner);
            }
            internal void SeedSource(long expiry = long.MaxValue)
            { Inner.Memory.Save(Source, new SavedBusinessSession { refreshToken = SourceToken, refreshExpiresAt = expiry }); }
            internal TrustedAliasCopyResult Copy()
            { return BusinessSessionStore.CopyTrustedAlias(Guard, Source, Target); }
            internal void SourceIntact(long expiry = long.MaxValue)
            {
                SavedBusinessSession saved;
                Check(Inner.Memory.TryLoad(Source, out saved) && saved.refreshToken == SourceToken && saved.refreshExpiresAt == expiry,
                    "Copy changed or deleted the source session");
            }
            internal void Block(string endpoint)
            {
                Inner.ThrowDelete = true;
                try { Guard.Delete(endpoint); throw new InvalidOperationException("Synthetic logout deletion unexpectedly succeeded"); }
                catch (InvalidOperationException error) { Check(error.Message == "synthetic_delete_denied", "Unexpected fixture logout failure"); }
                finally { Inner.ThrowDelete = false; }
                SavedBusinessSession ignored;
                Check(!new GuardedSessionStore(Inner).TryLoad(endpoint, out ignored), "Logout guard did not survive a new wrapper");
            }
            public void Dispose()
            {
                Inner.ClearFaults();
                // Explicit save clears only this UUID's tombstone, then direct
                // fixture-store deletion removes the synthetic value without
                // creating a new logout. No unrelated path is scanned.
                Guard.Save(Source, new SavedBusinessSession { refreshToken = SourceToken, refreshExpiresAt = long.MaxValue });
                Inner.Delete(Source);
                Guard.Save(Target, new SavedBusinessSession { refreshToken = SourceToken, refreshExpiresAt = long.MaxValue });
                Inner.Delete(Target);
            }
        }

        public static void Run()
        {
            CheckCount = 0;
            SuccessAndIdempotence(); MissingAndExpired(); PreserveExisting(); LogoutGuards(); StorageFailures(); GuardRaces();
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            MacPlatformStore();
#endif
            Debug.Log("SERVER_ENDPOINT_MIGRATION_CHECKS PASS checks=" + CheckCount +
                " scope=synthetic_memory_and_unique_guard_files_plus_macos_uuid_keychain_when_macos_no_user_keys_no_tokens_logged_no_network");
        }
        private static void Check(bool condition, string message)
        { CheckCount++; if (!condition) throw new InvalidOperationException(message); }

        private static void SuccessAndIdempotence()
        {
            using (var f = new Fixture())
            {
                f.SeedSource();
                Check(BusinessSessionStore.CopyTrustedAlias(f.Guard, f.Source + "/", f.Target + "/") == TrustedAliasCopyResult.Copied,
                    "A trusted normalized alias was not copied");
                f.SourceIntact();
                SavedBusinessSession saved;
                Check(f.Guard.TryLoad(f.Target, out saved) && saved.refreshToken == SourceToken && saved.refreshExpiresAt == long.MaxValue,
                    "Copied session did not read back exactly");
                Check(f.Inner.Writes == 1 && f.Inner.Deletes == 0, "Successful copy wrote/deleted more than destination once");
                saved.refreshToken = OtherToken;
                Check(f.Guard.TryLoad(f.Target, out saved) && saved.refreshToken == SourceToken, "A caller's returned object aliases copied storage");
                Check(f.Copy() == TrustedAliasCopyResult.ExistingDestination && f.Inner.Writes == 1, "Repeated copy overwrote the destination");
                f.Inner.ThrowProbe = f.Inner.ThrowRead = f.Inner.ThrowSave = true;
                Check(BusinessSessionStore.CopyTrustedAlias(f.Guard, f.Source, f.Source + "/") == TrustedAliasCopyResult.ExistingDestination &&
                    f.Inner.Writes == 1, "Same-key copy performed storage IO or wrote");
            }
        }
        private static void MissingAndExpired()
        {
            using (var f = new Fixture())
            {
                Check(f.Copy() == TrustedAliasCopyResult.NoSavedSession && f.Inner.Writes == 0 && f.Inner.Deletes == 0,
                    "Missing source was copied or deleted");
                long expired = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1;
                f.SeedSource(expired);
                Check(f.Copy() == TrustedAliasCopyResult.NoSavedSession && f.Inner.Writes == 0 && f.Inner.Deletes == 0,
                    "Expired source was copied or deleted");
                f.SourceIntact(expired);
            }
        }
        private static void PreserveExisting()
        {
            using (var f = new Fixture())
            {
                f.SeedSource(); f.Inner.Memory.Save(f.Target, new SavedBusinessSession { refreshToken = OtherToken, refreshExpiresAt = 1 });
                f.Inner.ThrowRead = true;
                Check(f.Copy() == TrustedAliasCopyResult.ExistingDestination && f.Inner.Writes == 0 && f.Inner.TargetReads == 0,
                    "Existing/unreadable destination was decoded, overwritten or mistaken for missing");
                SavedBusinessSession saved;
                Check(f.Inner.Memory.TryLoad(f.Target, out saved) && saved.refreshToken == OtherToken && saved.refreshExpiresAt == 1,
                    "An existing different/expired destination changed");
                f.SourceIntact();
            }
        }
        private static void LogoutGuards()
        {
            using (var f = new Fixture())
            {
                f.SeedSource(); f.Inner.Memory.Save(f.Target, new SavedBusinessSession { refreshToken = OtherToken, refreshExpiresAt = long.MaxValue });
                f.Guard.Delete(f.Target);
                SavedBusinessSession ignored;
                Check(!f.Inner.Memory.TryLoad(f.Target, out ignored), "Successful target logout retained its stored session");
                Check(f.Copy() == TrustedAliasCopyResult.DestinationLoggedOut && f.Inner.Writes == 0,
                    "Successful logout lost its tombstone and was resurrected by alias copy");
                Check(!new GuardedSessionStore(f.Inner).TryLoad(f.Target, out ignored), "Successful target logout was not durable across wrappers");
                f.SourceIntact();
            }
            using (var f = new Fixture())
            {
                f.SeedSource(); f.Guard.Delete(f.Source);
                SavedBusinessSession ignored;
                Check(!f.Inner.Memory.TryLoad(f.Source, out ignored), "Successful source logout did not delete its stored session");
                // A raw underlying value cannot bypass the wrapper tombstone;
                // this also exercises a new wrapper observing durable intent.
                f.SeedSource();
                Check(!new GuardedSessionStore(f.Inner).TryLoad(f.Source, out ignored) && f.Copy() == TrustedAliasCopyResult.NoSavedSession &&
                    f.Inner.Writes == 0, "Successful source logout was bypassed during copy");
                f.SourceIntact();
            }
            using (var f = new Fixture())
            {
                f.SeedSource(); f.Block(f.Target);
                Check(f.Copy() == TrustedAliasCopyResult.DestinationLoggedOut && f.Inner.Writes == 0,
                    "Copy resurrected a logged-out destination");
                SavedBusinessSession ignored;
                Check(!new GuardedSessionStore(f.Inner).TryLoad(f.Target, out ignored), "Copy cleared a destination logout guard");
                f.SourceIntact();
            }
            using (var f = new Fixture())
            {
                f.SeedSource(); f.Block(f.Source);
                Check(f.Copy() == TrustedAliasCopyResult.NoSavedSession && f.Inner.Writes == 0,
                    "Copy bypassed a source logout guard");
                f.SourceIntact();
            }
        }
        private static void StorageFailures()
        {
            using (var f = new Fixture())
            {
                f.SeedSource();
                Check(BusinessSessionStore.CopyTrustedAlias(f.Inner.Memory, f.Source, f.Target) == TrustedAliasCopyResult.StorageUnavailable,
                    "Unguarded storage was accepted");
                Check(BusinessSessionStore.CopyTrustedAlias(new GuardedSessionStore(new NoProbeStore()), f.Source, f.Target) ==
                    TrustedAliasCopyResult.StorageUnavailable, "Unknown non-probing storage was accepted");
                Check(BusinessSessionStore.CopyTrustedAlias(f.Guard, "http://user:password@invalid", f.Target) == TrustedAliasCopyResult.StorageUnavailable &&
                    f.Inner.Writes == 0, "Invalid URL mutated storage");
                f.SourceIntact();
            }
            // Each fixed case has its own UUID; failures are not retried until
            // success. No write/readback failure is allowed to alter the source.
            for (int failure = 0; failure < 6; failure++)
                using (var f = new Fixture())
                {
                    f.SeedSource();
                    f.Inner.ThrowProbe = failure == 0; f.Inner.ThrowSave = failure == 1;
                    f.Inner.ThrowRead = failure == 2; f.Inner.FalseRead = failure == 3;
                    f.Inner.CorruptRead = failure == 4; f.Inner.NoWrite = failure == 5;
                    Check(f.Copy() == TrustedAliasCopyResult.StorageUnavailable, "Storage/probe/readback failure reported success");
                    f.SourceIntact();
                    Check(f.Inner.Deletes == 0, "Failed copy deleted a source or destination");
                }
            using (var f = new Fixture())
            {
                f.SeedSource(); f.Inner.MutateSaveArgument = true;
                Check(f.Copy() == TrustedAliasCopyResult.StorageUnavailable, "Mutated save argument bypassed exact readback verification");
                f.SourceIntact();
            }
            for (int failure = 0; failure < 3; failure++)
                using (var f = new Fixture())
                {
                    f.SeedSource();
                    f.Inner.FalseSourceRead = failure == 0; f.Inner.NullSourceRead = failure == 1; f.Inner.InvalidSourceRead = failure == 2;
                    Check(f.Copy() == TrustedAliasCopyResult.StorageUnavailable && f.Inner.Writes == 0 && f.Inner.Deletes == 0,
                        "Existing source read/decode failure was misreported as no saved session");
                    f.SourceIntact();
                }
        }
        private static void GuardRaces()
        {
            for (int stage = 0; stage < 3; stage++)
                using (var f = new Fixture())
                {
                    f.SeedSource(); bool blocked = false;
                    Action<string> blockTarget = endpoint =>
                    { if (endpoint == f.Target && !blocked) { blocked = true; f.Block(f.Target); } };
                    if (stage == 0) f.Inner.AfterProbe = blockTarget;
                    if (stage == 1) f.Inner.AfterSave = blockTarget;
                    if (stage == 2) f.Inner.AfterRead = blockTarget;
                    Check(f.Copy() == TrustedAliasCopyResult.DestinationLoggedOut, "Mid-copy destination logout was not preserved");
                    SavedBusinessSession ignored;
                    Check(!new GuardedSessionStore(f.Inner).TryLoad(f.Target, out ignored), "Mid-copy guard was cleared");
                    f.SourceIntact();
                }
        }
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
        private static void MacPlatformStore()
        {
            string origin = "https://migration-" + Guid.NewGuid().ToString("N") + ".invalid";
            string source = origin + "/mac-source", target = origin + "/mac-target";
            var inner = new MacSessionStore();
            var guard = new GuardedSessionStore(inner);
            var probe = (IBusinessSessionSlotProbe)inner;
            var fixture = new SavedBusinessSession { refreshToken = SourceToken, refreshExpiresAt = long.MaxValue };
            try
            {
                Check(!probe.HasSlot(source) && !probe.HasSlot(target), "Fresh Mac UUID keys unexpectedly existed");
                guard.Save(source, fixture);
                SavedBusinessSession saved;
                Check(probe.HasSlot(source) && !probe.HasSlot(target) && guard.TryLoad(source, out saved) &&
                    saved.refreshToken == SourceToken && saved.refreshExpiresAt == long.MaxValue,
                    "Actual Mac source probe/save/load failed");
                Check(BusinessSessionStore.CopyTrustedAlias(guard, source, target) == TrustedAliasCopyResult.Copied,
                    "Actual Mac trusted alias copy failed");
                Check(probe.HasSlot(target) && guard.TryLoad(target, out saved) && saved.refreshToken == SourceToken &&
                    saved.refreshExpiresAt == long.MaxValue && guard.TryLoad(source, out saved) && saved.refreshToken == SourceToken,
                    "Actual Mac alias copy/readback lost target or source");
                Check(BusinessSessionStore.CopyTrustedAlias(guard, source, target) == TrustedAliasCopyResult.ExistingDestination,
                    "Actual Mac existing target was not preserved");
                guard.Delete(target);
                Check(!probe.HasSlot(target) && !new GuardedSessionStore(inner).TryLoad(target, out saved) &&
                    BusinessSessionStore.CopyTrustedAlias(guard, source, target) == TrustedAliasCopyResult.DestinationLoggedOut,
                    "Actual Mac successful logout did not preserve destination tombstone");
                guard.Save(target, new SavedBusinessSession { refreshToken = OtherToken, refreshExpiresAt = long.MaxValue });
                Check(probe.HasSlot(target) && guard.TryLoad(target, out saved) && saved.refreshToken == OtherToken &&
                    BusinessSessionStore.CopyTrustedAlias(guard, source, target) == TrustedAliasCopyResult.ExistingDestination &&
                    guard.TryLoad(target, out saved) && saved.refreshToken == OtherToken,
                    "Actual Mac explicit save did not unblock/preserve a different target session");
                guard.Delete(source);
                Check(!probe.HasSlot(source) && !new GuardedSessionStore(inner).TryLoad(source, out saved),
                    "Actual Mac source logout retained a restorable session");
                guard.Save(source, fixture);
                Check(probe.HasSlot(source) && guard.TryLoad(source, out saved) && saved.refreshToken == SourceToken,
                    "Actual Mac explicit source save did not clear its tombstone");
                Debug.Log("SERVER_ENDPOINT_MIGRATION_MAC_SCOPE PASS isolated_uuid_keychain_probe_copy_load_logout_save no_http_no_user_keys");
            }
            finally
            {
                bool cleanupFailed = false;
                foreach (string endpoint in new[] { source, target })
                {
                    try
                    {
                        // Explicit Save clears only this test UUID's guard.
                        // Direct inner deletion then leaves no new tombstone.
                        guard.Save(endpoint, fixture); inner.Delete(endpoint);
                        if (probe.HasSlot(endpoint)) cleanupFailed = true;
                    }
                    catch (Exception) { cleanupFailed = true; }
                }
                if (cleanupFailed) throw new InvalidOperationException("Isolated Mac UUID session cleanup failed");
            }
        }
#endif
    }
}
#endif
