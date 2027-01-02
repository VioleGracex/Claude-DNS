using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static byte[] BuildSyntheticAsar(Dictionary<string, byte[]> files) {
   var fileMap = new Dictionary<string, object>(StringComparer.Ordinal);
   using var payload = new MemoryStream();
   foreach (var kv in files) {
    long offset = payload.Position;
    payload.Write(kv.Value, 0, kv.Value.Length);
    fileMap[kv.Key] = new { size = kv.Value.Length, offset = offset.ToString(System.Globalization.CultureInfo.InvariantCulture) };
   }
   byte[] jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { files = fileMap }));
   int alignedJsonLen = (jsonBytes.Length + 3) & ~3;
   uint innerPayload = (uint)(4 + alignedJsonLen);
   uint headerSize = 4 + innerPayload;

   using var ms = new MemoryStream();
   using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
   bw.Write((uint)4);
   bw.Write(headerSize);
   bw.Write(innerPayload);
   bw.Write((uint)jsonBytes.Length);
   bw.Write(jsonBytes);
   for (int p = jsonBytes.Length; p < alignedJsonLen; p++) bw.Write((byte)0);
   bw.Flush();
   payload.Position = 0;
   payload.CopyTo(ms);
   return ms.ToArray();
  }

  static bool TryCreateDirectoryJunction(string linkPath, string targetDir) {
   try {
    var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetDir}\"") {
     CreateNoWindow = true,
     UseShellExecute = false,
     RedirectStandardOutput = true,
     RedirectStandardError = true
    };
    using var p = Process.Start(psi);
    p.WaitForExit(5000);
    return p.ExitCode == 0;
   } catch {
    return false;
   }
  }

  public static void RunPatcherTests() {
   string root = Path.Combine(Path.GetTempPath(), "agdns-patcher-tests-" + Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(root);

   try {
    // 1. Discovery allowlist: rogue cwd/Downloads/Desktop files are ignored; only allowlisted structure is found.
    {
     string fx = Path.Combine(root, "t01-allowlist");
     string vault = Path.Combine(root, "v01");
     Directory.CreateDirectory(Path.Combine(fx, "Downloads"));
     Directory.CreateDirectory(Path.Combine(fx, "Desktop"));
     File.WriteAllText(Path.Combine(fx, "Downloads", "main.js"), "console.log('rogue');");
     File.WriteAllBytes(Path.Combine(fx, "Desktop", "agy.exe"), new byte[] { 0x4D, 0x5A, 0x00, 0x00 });
     File.WriteAllBytes(Path.Combine(fx, "language_server.exe"), new byte[] { 0x4D, 0x5A, 0x00, 0x00 });

     var emptyScan = PatchScanner.Scan(new PatchScanOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false
     });
     Check(emptyScan.Length == 3 && emptyScan.All(s => s.State == PatchState.NotInstalled && s.TargetPath == null),
      "patcher allowlist: non-allowlisted Downloads/Desktop/root files are ignored");

     string lsPath = Path.Combine(fx, "Antigravity", "resources", "bin", "language_server.exe");
     string idePath = Path.Combine(fx, "Antigravity IDE", "resources", "app", "out", "main.js");
     string agyPath = Path.Combine(fx, "agy", "agy.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(lsPath));
     Directory.CreateDirectory(Path.GetDirectoryName(idePath));
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));
     File.WriteAllBytes(lsPath, new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x11, 0x22, 0x33, 0x44 });
     File.WriteAllText(idePath, "// clean-room fixture\nconst mode = 'default';\n");
     File.WriteAllBytes(agyPath, new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x55, 0x66, 0x77, 0x88 });

     var foundScan = PatchScanner.Scan(new PatchScanOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false
     });
     Check(foundScan.All(s => s.State == PatchState.IncompatibleVersion &&
                              s.ReasonCode == PatcherCodes.NoVerifiedRuleForBuild &&
                              s.Message == PatcherMessages.NoVerifiedRuleMessage &&
                              !string.IsNullOrEmpty(s.TargetPath) &&
                              !s.CanApply),
      "patcher allowlist & honest fail-closed: allowlisted targets found and fail closed under BuiltIn catalog");
    }

    // 2. Symlink / reparse point rejection (handle-based FILE_FLAG_OPEN_REPARSE_POINT / GetFileInformationByHandleEx).
    {
     string fx = Path.Combine(root, "t02-reparse");
     string vault = Path.Combine(root, "v02");
     string outsideTarget = Path.Combine(root, "t02-outside-target");
     string ideAppOut = Path.Combine(outsideTarget, "app", "out");
     Directory.CreateDirectory(ideAppOut);
     string realMainJs = Path.Combine(ideAppOut, "main.js");
     string originalJs = "const fixtureFlag = 'alpha';";
     File.WriteAllText(realMainJs, originalJs);

     string ideDir = Path.Combine(fx, "Antigravity IDE");
     Directory.CreateDirectory(ideDir);
     string junctionResources = Path.Combine(ideDir, "resources");
     bool junctionOk = TryCreateDirectoryJunction(junctionResources, outsideTarget);
     Check(junctionOk, "patcher reparse fixture: NTFS directory junction created in %TEMP%");

     var scanOpts = new PatchScanOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false,
      Catalog = new PatchRuleCatalog(new[] {
       new PatchRule("fixture-js-reparse", PatchTargetId.AntigravityIde, "Fixture JS", "Test", null, null,
        PatchKind.TextReplace, ImmutableArray<PatchByteSite>.Empty,
        ImmutableArray.Create(new PatchTextReplacement("s1", "'alpha'", "'beta'", false)), false)
      })
     };
     var status = PatchScanner.ScanTarget(PatchTargetId.AntigravityIde, scanOpts);
     Check(status.State == PatchState.IncompatibleVersion &&
           status.ReasonCode == PatcherCodes.SymlinkOrReparseRejected &&
           status.TargetPath == null &&
           !status.CanApply,
      "patcher reparse: PatchScanner refuses NTFS junction with REPARSE_POINT_REJECTED");

     var execOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, Catalog = scanOpts.Catalog
     };
     var applyReparse = PatchExecutor.Apply(PatchTargetId.AntigravityIde, "fixture-js-reparse", null, execOpts);
     Check(!applyReparse.Success &&
           applyReparse.ReasonCode == PatcherCodes.SymlinkOrReparseRejected &&
           File.ReadAllText(realMainJs) == originalJs,
      "patcher reparse: PatchExecutor refuses apply through reparse point and leaves target untouched");

     // Also verify vault reparse point refusal.
     string reparseVault = Path.Combine(root, "v02-junction");
     string vaultReal = Path.Combine(root, "v02-real");
     Directory.CreateDirectory(vaultReal);
     Check(TryCreateDirectoryJunction(reparseVault, vaultReal), "patcher reparse fixture: vault junction created");
     bool vaultRefused = false;
     try {
      using var _ = new PatchJournal(reparseVault).AcquireLock();
     } catch (PatcherException ex) when (ex.Code == PatcherCodes.SymlinkOrReparseRejected) {
      vaultRefused = true;
     }
     Check(vaultRefused, "patcher reparse: PatchJournal refuses reparse point vault root");
    }

    // 3. ASAR / PE / package.json version parsing + rule validator safety checks.
    {
     string fx = Path.Combine(root, "t03-versions");
     string vault = Path.Combine(root, "v03");

     // ASAR header reader for Antigravity language_server.exe
     string lsPath = Path.Combine(fx, "Antigravity", "resources", "bin", "language_server.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(lsPath));
     File.WriteAllBytes(lsPath, new byte[] { 0x4D, 0x5A, 0x00, 0x00, 0x01, 0x02, 0x03, 0x04 });
     string asarPath = Path.Combine(fx, "Antigravity", "resources", "app.asar");
     File.WriteAllBytes(asarPath, BuildSyntheticAsar(new Dictionary<string, byte[]> {
      ["package.json"] = Encoding.UTF8.GetBytes("{\"name\":\"antigravity\",\"version\":\"2.18.4\"}")
     }));
     Check(PatchScanner.TryReadAsarVersion(asarPath) == "2.18.4",
      "patcher version: clean-room ASAR parser extracts package.json version");

     // Malformed ASAR checks (truncated / bogus header size / out-of-bounds entry)
     string badAsar = Path.Combine(root, "bad.asar");
     File.WriteAllBytes(badAsar, new byte[] { 4, 0, 0, 0, 255, 255, 255, 127, 1, 0, 0, 0, 1, 0, 0, 0 });
     Check(PatchScanner.TryReadAsarVersion(badAsar) == null,
      "patcher version: malformed/oversized ASAR header fails closed safely");

     // package.json for Antigravity IDE
     string idePath = Path.Combine(fx, "Antigravity IDE", "resources", "app", "out", "main.js");
     Directory.CreateDirectory(Path.GetDirectoryName(idePath));
     File.WriteAllText(idePath, "console.log('ide');");
     File.WriteAllText(Path.Combine(fx, "Antigravity IDE", "resources", "app", "package.json"), "{\"name\":\"ide\",\"version\":\"2.6.1\"}");

     // Real Windows PE copy for CliAgy version detection
     string agyPath = Path.Combine(fx, "agy", "agy.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));
     File.Copy(Environment.ProcessPath, agyPath, overwrite: true);
     File.SetAttributes(agyPath, File.GetAttributes(agyPath) & ~FileAttributes.ReadOnly);

     var statuses = PatchScanner.Scan(new PatchScanOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false
     });
     var lsStat = statuses.Single(s => s.TargetId == PatchTargetId.Antigravity);
     var ideStat = statuses.Single(s => s.TargetId == PatchTargetId.AntigravityIde);
     var agyStat = statuses.Single(s => s.TargetId == PatchTargetId.CliAgy);

     Check(lsStat.Version == "2.18.4" && lsStat.VersionSource == "AsarHeader",
      "patcher version: Antigravity resolves version from app.asar header");
     Check(ideStat.Version == "2.6.1" && ideStat.VersionSource == "PackageJson",
      "patcher version: Antigravity IDE resolves version from package.json");
     Check(!string.IsNullOrWhiteSpace(agyStat.Version) && agyStat.VersionSource == "PEFileVersion",
      "patcher version: CLI resolves PE FileVersionInfo (" + agyStat.Version + ")");

     // Rule validation rejects auth-bypass identifiers and non-length-preserving binary rules.
     Check(!PatchRuleCatalog.ValidateRule(new PatchRule(
      "bad-auth", PatchTargetId.AntigravityIde, "Bad", "Bad", null, null,
      PatchKind.TextReplace, ImmutableArray<PatchByteSite>.Empty,
      ImmutableArray.Create(new PatchTextReplacement("s1", "x.hasValidAuth", "true", false))
     ), out string authErr) && authErr.Contains(PatcherCodes.AuthBypassForbidden),
      "patcher rules: auth bypass rules (hasValidAuth) are rejected");

     Check(!PatchRuleCatalog.ValidateRule(new PatchRule(
      "bad-len", PatchTargetId.CliAgy, "BadLen", "BadLen", null, null,
      PatchKind.BinaryFixedLength,
      ImmutableArray.Create(new PatchByteSite("s1", "AA BB CC DD 11 22", 2, "CC DD", "EE", false)),
      ImmutableArray<PatchTextReplacement>.Empty
     ), out _),
      "patcher rules: binary rule with mismatched replacement byte length is rejected");
    }

    // 4 & 5 & 8. Dry-run zero-write, backup + atomic apply + verify, Electron cache cleanup, ambiguity & multi-site, idempotent re-apply.
    {
     string fx = Path.Combine(root, "t04-apply");
     string vault = Path.Combine(root, "v04");
     string agyPath = Path.Combine(fx, "agy", "agy.exe");
     string idePath = Path.Combine(fx, "Antigravity IDE", "resources", "app", "out", "main.js");
     string cacheRoot = Path.Combine(root, "t04-cache");
     string cachedData = Path.Combine(cacheRoot, "CachedData");
     string codeCacheJs = Path.Combine(cacheRoot, "Code Cache", "js");
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));
     Directory.CreateDirectory(Path.GetDirectoryName(idePath));
     Directory.CreateDirectory(cachedData);
     Directory.CreateDirectory(codeCacheJs);
     File.WriteAllText(Path.Combine(cachedData, "stale.jsc"), "stale");
     File.WriteAllText(Path.Combine(codeCacheJs, "stale.bin"), "stale");

     // Synthetic binary with TWO identical 6-byte markers: 48 8B 05 10 20 30 -> patch middle 2 bytes 10 20 -> 90 90.
     byte[] binOrig = new byte[] {
      0x4D, 0x5A, 0x00, 0x01,
      0x48, 0x8B, 0x05, 0x10, 0x20, 0x30,
      0xAA, 0xBB,
      0x48, 0x8B, 0x05, 0x10, 0x20, 0x30,
      0xCC, 0xDD
     };
     File.WriteAllBytes(agyPath, binOrig);
     string binOrigSha = PatcherNativeIo.Sha256Hex(binOrig);

     // Synthetic JS target with UTF-8 BOM.
     byte[] jsUtf8 = Encoding.UTF8.GetBytes("/* clean-room */\nconst regionHint = 'pending';\n");
     byte[] jsWithBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(jsUtf8).ToArray();
     File.WriteAllBytes(idePath, jsWithBom);
     string ideOrigSha = PatcherNativeIo.Sha256Hex(jsWithBom);

     var uniqueRule = new PatchRule(
      "cli-unique-check", PatchTargetId.CliAgy, "CLI Unique", "Require single site", null, null,
      PatchKind.BinaryFixedLength,
      ImmutableArray.Create(new PatchByteSite("u1", "48 8B 05 10 20 30", 3, "10 20", "90 90", AllowMultiple: false)),
      ImmutableArray<PatchTextReplacement>.Empty, false
     );
     var multiRule = new PatchRule(
      "cli-multi-fixture", PatchTargetId.CliAgy, "CLI Multi", "Multi site fixture", null, null,
      PatchKind.BinaryFixedLength,
      ImmutableArray.Create(new PatchByteSite("m1", "48 8B 05 10 20 30", 3, "10 20", "90 90", AllowMultiple: true)),
      ImmutableArray<PatchTextReplacement>.Empty, false
     );
     var ideRule = new PatchRule(
      "ide-text-fixture", PatchTargetId.AntigravityIde, "IDE Text", "Text fixture", null, null,
      PatchKind.TextReplace, ImmutableArray<PatchByteSite>.Empty,
      ImmutableArray.Create(new PatchTextReplacement("t1", "regionHint = 'pending'", "regionHint = 'configured'", false)),
      false
     );
     var catalog = new PatchRuleCatalog(new[] { uniqueRule, multiRule, ideRule });

     var execOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false,
      CacheRootsOverride = new[] { cacheRoot }, Catalog = catalog
     };

     // Ambiguity refusal when AllowMultiple = false and 2 hits exist.
     var ambigDry = PatchExecutor.PreviewDryRun(PatchTargetId.CliAgy, "cli-unique-check", execOpts);
     Check(!ambigDry.Success && ambigDry.ReasonCode == PatcherCodes.AmbiguousMatch,
      "patcher dry-run: non-unique signature refused when AllowMultiple=false");

     // Dry-run zero-write guarantee.
     DateTime beforeMtime = File.GetLastWriteTimeUtc(agyPath);
     var dryPlan = PatchExecutor.PreviewDryRun(PatchTargetId.CliAgy, "cli-multi-fixture", execOpts);
     Check(dryPlan.Success &&
           dryPlan.Hunks.Length == 2 &&
           dryPlan.OriginalSha256 == binOrigSha &&
           dryPlan.PredictedSha256 != binOrigSha &&
           dryPlan.PredictedSize == dryPlan.OriginalSize &&
           !Directory.Exists(vault) &&
           PatcherNativeIo.Sha256Hex(File.ReadAllBytes(agyPath)) == binOrigSha &&
           File.GetLastWriteTimeUtc(agyPath) == beforeMtime,
      "patcher dry-run: returns exact hunks and predicted hash with zero disk writes");

     // Apply multi-site binary rule + verify vault backup + no .bak sidecar + post-write verify.
     var applyBin = PatchExecutor.Apply(PatchTargetId.CliAgy, "cli-multi-fixture", binOrigSha, execOpts);
     string vaultBackupPath = new PatchJournal(vault).BackupPathFor(binOrigSha);
     Check(applyBin.Success &&
           applyBin.ResultingState == PatchState.Patched &&
           applyBin.AfterSha256 == dryPlan.PredictedSha256 &&
           applyBin.JournalGeneration == 2 &&
           File.Exists(vaultBackupPath) &&
           !File.Exists(agyPath + ".bak") &&
           !File.Exists(agyPath + ".agybak") &&
           Directory.GetFiles(Path.GetDirectoryName(agyPath), "*.agdns.tmp").Length == 0,
      $"patcher apply: vault backup created, atomic replace + post-write verify passed, no sibling .bak/tmp (ok={applyBin.Success}, code={applyBin.ReasonCode}, gen={applyBin.JournalGeneration})");

     // Apply text rule on IDE target + verify BOM preservation + Electron cache cleanup.
     var applyIde = PatchExecutor.Apply(PatchTargetId.AntigravityIde, "ide-text-fixture", ideOrigSha, execOpts);
     byte[] ideAfterBytes = File.ReadAllBytes(idePath);
     Check(applyIde.Success &&
           applyIde.CacheCleared &&
           !Directory.Exists(cachedData) &&
           !Directory.Exists(codeCacheJs) &&
           ideAfterBytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }) &&
           Encoding.UTF8.GetString(ideAfterBytes, 3, ideAfterBytes.Length - 3).Contains("regionHint = 'configured'"),
      "patcher apply: IDE JS patch preserves UTF-8 BOM and clears Electron CachedData/Code Cache/js");

     // Idempotent re-apply no-op.
     var reapply = PatchExecutor.Apply(PatchTargetId.CliAgy, "cli-multi-fixture", null, execOpts);
     Check(reapply.Success &&
           reapply.ResultingState == PatchState.Patched &&
           reapply.ReasonCode == PatcherCodes.AlreadyPatched &&
           reapply.AfterSha256 == applyBin.AfterSha256 &&
           reapply.JournalGeneration == applyIde.JournalGeneration,
      $"patcher idempotent: re-applying Patched target is a safe no-op (gen={reapply.JournalGeneration})");

     // Clean restore recovers exact original bytes.
     var restoreBin = PatchExecutor.Restore(PatchTargetId.CliAgy, execOpts);
     Check(restoreBin.Success &&
           restoreBin.ResultingState == PatchState.Unpatched &&
           restoreBin.AfterSha256 == binOrigSha &&
           File.ReadAllBytes(agyPath).SequenceEqual(binOrig),
      "patcher restore: restores exact original binary bytes from verified vault backup");
    }

    // 6. Locked-target refusal (TARGET_IN_USE) without killing any process.
    {
     string fx = Path.Combine(root, "t06-locked");
     string vault = Path.Combine(root, "v06");
     string lsPath = Path.Combine(fx, "Antigravity", "resources", "bin", "language_server.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(lsPath));
     byte[] orig = new byte[] { 0x4D, 0x5A, 0xAA, 0xBB, 0xCC, 0xDD, 0x01, 0x02 };
     File.WriteAllBytes(lsPath, orig);

     var rule = new PatchRule(
      "ls-lock-test", PatchTargetId.Antigravity, "LockTest", "LockTest", null, null,
      PatchKind.BinaryFixedLength,
      ImmutableArray.Create(new PatchByteSite("l1", "AA BB CC DD 01 02", 4, "01 02", "03 04", false)),
      ImmutableArray<PatchTextReplacement>.Empty, false
     );
     var execOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, Catalog = new PatchRuleCatalog(new[] { rule })
     };

     using (var held = new FileStream(lsPath, FileMode.Open, FileAccess.Read, FileShare.Read)) {
      var res = PatchExecutor.Apply(PatchTargetId.Antigravity, "ls-lock-test", null, execOpts);
      Check(!res.Success && res.ReasonCode == PatcherCodes.TargetInUse,
       "patcher lock-in-use: Apply refuses TARGET_IN_USE when target is held open");
     }
     Check(File.ReadAllBytes(lsPath).SequenceEqual(orig),
      "patcher lock-in-use: target bytes unchanged after TARGET_IN_USE refusal");

     // Also test Restore when patched target is held open.
     var applied = PatchExecutor.Apply(PatchTargetId.Antigravity, "ls-lock-test", null, execOpts);
     Check(applied.Success, "patcher lock-in-use setup: target patched before restore lock check");
     using (var held = new FileStream(lsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
      var resRestore = PatchExecutor.Restore(PatchTargetId.Antigravity, execOpts);
      Check(!resRestore.Success && resRestore.ReasonCode == PatcherCodes.TargetInUse,
       "patcher lock-in-use: Restore refuses TARGET_IN_USE when target is held open");
     }
    }

    // 7. Partial-write / corrupted-temp recovery + partial binary detection.
    {
     string fx = Path.Combine(root, "t07-recovery");
     string vault = Path.Combine(root, "v07");
     string agyPath = Path.Combine(fx, "agy", "agy.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));
     byte[] orig = new byte[] {
      0x4D, 0x5A, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66,
      0x99,
      0x11, 0x22, 0x33, 0x44, 0x55, 0x66
     };
     File.WriteAllBytes(agyPath, orig);
     string origSha = PatcherNativeIo.Sha256Hex(orig);

     var rule = new PatchRule(
      "agy-rec-test", PatchTargetId.CliAgy, "Recovery", "Recovery", null, null,
      PatchKind.BinaryFixedLength,
      ImmutableArray.Create(new PatchByteSite("r1", "11 22 33 44 55 66", 4, "55 66", "77 88", AllowMultiple: true)),
      ImmutableArray<PatchTextReplacement>.Empty, false
     );

     // 7a: Corrupted temp file before replace leaves real target intact.
     var corruptTempOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false,
      Catalog = new PatchRuleCatalog(new[] { rule }),
      BeforeReplaceTestHook = tmpPath => {
       // Simulate corrupted/truncated write on staged temp before File.Replace.
       return false;
      }
     };
     var failCorrupt = PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-rec-test", origSha, corruptTempOpts);
     Check(!failCorrupt.Success &&
           failCorrupt.ReasonCode == PatcherCodes.PostWriteVerifyFailed &&
           File.ReadAllBytes(agyPath).SequenceEqual(orig) &&
           Directory.GetFiles(Path.GetDirectoryName(agyPath), "*.agdns.tmp").Length == 0,
      "patcher recovery: aborted/corrupted staging temp leaves original target untouched and cleans temp");

     // 7b: Interrupted transaction mid-apply ("Applying" journal + modified target) -> Scan reports RecoveryNeeded -> Restore heals.
     var crashOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false,
      Catalog = new PatchRuleCatalog(new[] { rule }),
      BeforeAtomicReplaceTestHook = (_, _) => throw new IOException("Simulated power loss before replace")
     };
     var crashRes = PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-rec-test", origSha, crashOpts);
     Check(!crashRes.Success && crashRes.ResultingState == PatchState.RecoveryNeeded,
      "patcher recovery: crash mid-apply records RecoveryNeeded");

     // Also simulate partial patch on disk (only first of two sites patched).
     byte[] partialDisk = (byte[])orig.Clone();
     partialDisk[6] = 0x77; partialDisk[7] = 0x88;
     File.WriteAllBytes(agyPath, partialDisk);

     var normalOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false,
      Catalog = new PatchRuleCatalog(new[] { rule })
     };
     var recScan = PatchScanner.ScanTarget(PatchTargetId.CliAgy, new PatchScanOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, Catalog = normalOpts.Catalog
     });
     Check(recScan.State == PatchState.RecoveryNeeded && recScan.CanRestore,
      "patcher recovery: interrupted journal state reports RecoveryNeeded with CanRestore=true");

     var healed = PatchExecutor.Restore(PatchTargetId.CliAgy, normalOpts);
     Check(healed.Success && healed.AfterSha256 == origSha && File.ReadAllBytes(agyPath).SequenceEqual(orig),
      "patcher recovery: Restore recovers exact original file after interrupted apply");

     // Clear journal state by deleting vault and verify standalone partial binary detection (1 patched + 1 unpatched site).
     Directory.Delete(vault, true);
     File.WriteAllBytes(agyPath, partialDisk);
     var partialScan = PatchScanner.ScanTarget(PatchTargetId.CliAgy, new PatchScanOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, Catalog = normalOpts.Catalog
     });
     Check(partialScan.State == PatchState.StaleAfterUpdate && partialScan.ReasonCode == PatcherCodes.PartialPatchDetected,
      "patcher partial-patch: mixed patched+unpatched sites are detected as StaleAfterUpdate, never Patched");
    }

    // 9. Stale-after-update restore refusal (STALE_AFTER_UPDATE).
    {
     string fx = Path.Combine(root, "t09-stale");
     string vault = Path.Combine(root, "v09");
     string agyPath = Path.Combine(fx, "agy", "agy.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));
     byte[] v1 = new byte[] { 0x4D, 0x5A, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06 };
     File.WriteAllBytes(agyPath, v1);

     var rule = new PatchRule(
      "agy-stale", PatchTargetId.CliAgy, "Stale", "Stale", null, null,
      PatchKind.BinaryFixedLength,
      ImmutableArray.Create(new PatchByteSite("s1", "01 02 03 04 05 06", 4, "05 06", "09 0A", false)),
      ImmutableArray<PatchTextReplacement>.Empty, false
     );
     var execOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, Catalog = new PatchRuleCatalog(new[] { rule })
     };
     Check(PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-stale", null, execOpts).Success,
      "patcher stale-after-update setup: v1 patched");

     // Simulate app auto-update replacing target binary with a newer build.
     byte[] v2 = new byte[] { 0x4D, 0x5A, 0xF0, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5 };
     File.WriteAllBytes(agyPath, v2);

     var scan = PatchScanner.ScanTarget(PatchTargetId.CliAgy, new PatchScanOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, Catalog = execOpts.Catalog
     });
     Check(scan.State == PatchState.StaleAfterUpdate && scan.ReasonCode == PatcherCodes.StaleAfterUpdate,
      "patcher stale-after-update: Scan detects externally updated build");

     var restoreRefused = PatchExecutor.Restore(PatchTargetId.CliAgy, execOpts);
     Check(!restoreRefused.Success &&
           restoreRefused.ReasonCode == PatcherCodes.StaleAfterUpdate &&
           File.ReadAllBytes(agyPath).SequenceEqual(v2),
      "patcher stale-after-update: Restore refuses STALE_AFTER_UPDATE and preserves updated build");
    }

    // 10. Vault CAS mismatch refusal (backup tampering + concurrent journal generation mismatch).
    {
     string fx = Path.Combine(root, "t10-cas");
     string vault = Path.Combine(root, "v10");
     string agyPath = Path.Combine(fx, "agy", "agy.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));
     byte[] orig = new byte[] { 0x4D, 0x5A, 0x10, 0x20, 0x30, 0x40, 0x50, 0x60 };
     File.WriteAllBytes(agyPath, orig);
     string origSha = PatcherNativeIo.Sha256Hex(orig);

     var rule = new PatchRule(
      "agy-cas", PatchTargetId.CliAgy, "CAS", "CAS", null, null,
      PatchKind.BinaryFixedLength,
      ImmutableArray.Create(new PatchByteSite("c1", "10 20 30 40 50 60", 4, "50 60", "70 80", false)),
      ImmutableArray<PatchTextReplacement>.Empty, false
     );
     var execOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, Catalog = new PatchRuleCatalog(new[] { rule })
     };
     var applied = PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-cas", origSha, execOpts);
     Check(applied.Success, "patcher CAS setup: applied");

     // 10a. Concurrent journal CAS mismatch check.
     var journal = new PatchJournal(vault);
     var staleSnap = journal.ReadSnapshotReadOnly();
     journal.CommitCas(staleSnap, doc => { doc.WriterVersion = "1.2.0-other"; });
     bool casRefused = false;
     try {
      journal.CommitCas(staleSnap, doc => { doc.WriterVersion = "1.2.0-stale"; });
     } catch (PatcherException ex) when (ex.Code == PatcherCodes.VaultCasMismatch) {
      casRefused = true;
     }
     Check(casRefused, "patcher CAS: stale journal generation/hash commit fails with VAULT_CAS_MISMATCH");

     // 10b. Corrupted vault backup refused on Restore.
     byte[] patchedOnDisk = File.ReadAllBytes(agyPath);
     string backupFile = journal.BackupPathFor(origSha);
     byte[] tampered = File.ReadAllBytes(backupFile);
     tampered[0] ^= 0xFF;
     File.WriteAllBytes(backupFile, tampered);

     var restoreTampered = PatchExecutor.Restore(PatchTargetId.CliAgy, execOpts);
     Check(!restoreTampered.Success &&
           restoreTampered.ReasonCode == PatcherCodes.VaultCasMismatch &&
           File.ReadAllBytes(agyPath).SequenceEqual(patchedOnDisk),
      "patcher CAS: tampered vault backup is refused with VAULT_CAS_MISMATCH without modifying target");
    }

    // 11. patcher.lock contention + separate UAC latch + PatcherCli integration.
    {
     string fx = Path.Combine(root, "t11-lock-cli");
     string vault = Path.Combine(root, "v11");
     string pendingRoot = Path.Combine(root, "p11");
     string idePath = Path.Combine(fx, "Antigravity IDE", "resources", "app", "out", "main.js");
     Directory.CreateDirectory(Path.GetDirectoryName(idePath));
     File.WriteAllText(idePath, "const badge = 'init';");

     var rules = new PatchRuleCatalog(new[] {
      new PatchRule("ide-cli-rule", PatchTargetId.AntigravityIde, "CLI Rule", "CLI Rule", null, null,
       PatchKind.TextReplace, ImmutableArray<PatchByteSite>.Empty,
       ImmutableArray.Create(new PatchTextReplacement("k1", "'init'", "'ready'", false)), false)
     });
     var execOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, PendingRoot = pendingRoot, IncludeHostPaths = false,
      Catalog = rules, LockTimeout = TimeSpan.FromMilliseconds(50)
     };

     // 11a. Hold patcher.lock and confirm contention refusal.
     var journal = new PatchJournal(vault);
     using (journal.AcquireLock()) {
      var contended = PatchExecutor.Apply(PatchTargetId.AntigravityIde, "ide-cli-rule", null, execOpts);
      Check(!contended.Success && contended.ReasonCode == PatcherCodes.PatcherLockContention,
       "patcher lock: concurrent Apply refuses PATCHER_LOCK_CONTENTION while patcher.lock is held");
     }

     // 11b. Separate UAC latch lifecycle (independent from DNS PendingElevation).
     string opId = Guid.NewGuid().ToString("N");
     var now = DateTimeOffset.UtcNow;
     PatcherPendingLatch.Mark(opId, "patcher-apply", now.AddSeconds(30), pendingRoot);
     Check(PatcherPendingLatch.Inspect(pendingRoot, journal.ReceiptsDirectory, now) == PatcherPendingLatch.LatchState.Busy,
      "patcher latch: active marker without receipt within grace window reports Busy");
     Check(PatcherPendingLatch.Inspect(pendingRoot, journal.ReceiptsDirectory, now.AddMinutes(5)) == PatcherPendingLatch.LatchState.Unresolved,
      "patcher latch: expired marker without receipt reports Unresolved");
     using (var session = PatcherPendingLatch.ReceiptSession.Begin(opId, "patcher-apply", journal, pendingRoot)) {
      Check(PatcherPendingLatch.Inspect(pendingRoot, journal.ReceiptsDirectory, now) == PatcherPendingLatch.LatchState.Busy,
       "patcher latch: held Started receipt keeps state Busy");
      Check(PatcherPendingLatch.InspectWithReceipt(pendingRoot,journal.ReceiptsDirectory,session)==PatcherPendingLatch.LatchState.None,
       "patcher latch: admitted apply skips only the Started receipt it holds");
      string other=Guid.NewGuid().ToString("N");
      PatcherPendingLatch.Mark(other,"patcher-apply",now.AddSeconds(30),pendingRoot);
      Check(PatcherPendingLatch.InspectWithReceipt(pendingRoot,journal.ReceiptsDirectory,session)==PatcherPendingLatch.LatchState.Busy,
       "patcher latch: admitted apply still refuses a different operation");
      PatcherPendingLatch.Clear(other,pendingRoot);
      execOpts.AdmittedReceipt=session;
      var admittedApply=PatchExecutor.Apply(PatchTargetId.AntigravityIde,"ide-cli-rule",null,execOpts);
      Check(admittedApply.Success&&File.ReadAllText(idePath).Contains("'ready'"),"patcher apply progresses through its own held receipt");
      session.Finish(0,admittedApply);
      execOpts.AdmittedReceipt=null;
     }
     Check(PatcherPendingLatch.Inspect(pendingRoot, journal.ReceiptsDirectory, now) == PatcherPendingLatch.LatchState.None,
      "patcher latch: terminal receipt retires marker cleanly");
     Check(PatchExecutor.Restore(PatchTargetId.AntigravityIde,execOpts).Success,"patcher held-receipt fixture restores original bytes");

     // 11c. PatcherCli end-to-end (--patcher-scan, --patcher-dry-run, --patcher-apply, --patcher-restore).
     string rulesJsonPath = Path.Combine(root, "rules11.json");
     File.WriteAllText(rulesJsonPath, JsonSerializer.Serialize(new { Schema = 1, Rules = rules.Rules }, PatcherJson.Options));

     var origOut = Console.Out;
     try {
      using var sw = new StringWriter();
      Console.SetOut(sw);

      Check(PatcherCli.TryHandle(new[] { "--patcher-scan", "--patcher-test-root", fx, "--patcher-vault", vault, "--patcher-rules", rulesJsonPath }, out int scanExit) && scanExit == 0,
       "patcher CLI: --patcher-scan succeeds with exit 0");
      Check(PatcherCli.TryHandle(new[] { "--patcher-dry-run", "ide", "--patcher-test-root", fx, "--patcher-vault", vault, "--patcher-rules", rulesJsonPath }, out int dryExit) && dryExit == 0,
       "patcher CLI: --patcher-dry-run succeeds with exit 0");
      Check(PatcherCli.TryHandle(new[] { "--patcher-apply", "ide", "--rule", "ide-cli-rule", "--patcher-test-root", fx, "--patcher-vault", vault, "--patcher-rules", rulesJsonPath }, out int applyExit) && applyExit == 0 &&
            File.ReadAllText(idePath).Contains("'ready'"),
       "patcher CLI: --patcher-apply applies verified rule");
      Check(PatcherCli.TryHandle(new[] { "--patcher-restore", "ide", "--patcher-test-root", fx, "--patcher-vault", vault }, out int restExit) && restExit == 0 &&
            File.ReadAllText(idePath).Contains("'init'"),
       "patcher CLI: --patcher-restore restores original file");
      Check(PatcherCli.TryHandle(new[] { "--patcher-apply", "ide", "--patcher-test-root", fx }, out int missingRuleExit) && missingRuleExit != 0,
       "patcher CLI: --patcher-apply without --rule is rejected");
     } finally {
      Console.SetOut(origOut);
     }
    }

    // 12. BuiltIn clean-room rules: Antigravity (x64 PE + ASAR), Antigravity IDE (regex JS + Electron cache), CliAgy (.gemini/bin + agy.version.json + PE arch gating).
    {
     Check(PatchRuleCatalog.BuiltIn.Rules.Length == 3 &&
           PatchRuleCatalog.BuiltIn.Find("antigravity-ls-region-x64") != null &&
           PatchRuleCatalog.BuiltIn.Find("antigravity-ide-region-js") != null &&
           PatchRuleCatalog.BuiltIn.Find("agy-cli-eligibility-x64") != null,
      "patcher built-in: all 3 clean-room verified rules are registered and validated");

     byte[] BuildSyntheticPe(ushort machine, byte[] payloadBytes) {
      // Minimal valid PE header: MZ at 0x00, e_lfanew = 0x80 at 0x3C, PE\0\0 + Machine at 0x80.
      byte[] pe = new byte[0x100 + payloadBytes.Length];
      pe[0] = 0x4D; pe[1] = 0x5A;
      BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
      pe[0x80] = 0x50; pe[0x81] = 0x45; pe[0x82] = 0x00; pe[0x83] = 0x00;
      BitConverter.GetBytes(machine).CopyTo(pe, 0x84);
      Buffer.BlockCopy(payloadBytes, 0, pe, 0x100, payloadBytes.Length);
      return pe;
     }

     string fx = Path.Combine(root, "t12-builtin");
     string vault = Path.Combine(root, "v12");
     string lsPath = Path.Combine(fx, "Antigravity", "resources", "bin", "language_server.exe");
     string asarPath = Path.Combine(fx, "Antigravity", "resources", "app.asar");
     string idePath = Path.Combine(fx, "Antigravity IDE", "resources", "app", "out", "main.js");
     string idePkgPath = Path.Combine(fx, "Antigravity IDE", "resources", "app", "package.json");
     string agyPath = Path.Combine(fx, ".gemini", "bin", "agy.exe");
     string agyVerPath = Path.Combine(fx, ".gemini", "bin", "agy.version.json");
     string cacheRoot = Path.Combine(root, "t12-cache");
     Directory.CreateDirectory(Path.GetDirectoryName(lsPath));
     Directory.CreateDirectory(Path.GetDirectoryName(idePath));
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));
     Directory.CreateDirectory(Path.Combine(cacheRoot, "CachedData"));

     byte[] lsAnchor = new byte[] { 0x80, 0x78, 0x08, 0x00, 0x74, 0x3B, 0x48, 0x8B, 0x54, 0x24, 0x70, 0x48, 0x89, 0x50, 0x60 };
     byte[] lsOrig = BuildSyntheticPe(0x8664, lsAnchor);
     File.WriteAllBytes(lsPath, lsOrig);
     File.WriteAllBytes(asarPath, BuildSyntheticAsar(new Dictionary<string, byte[]> {
      ["package.json"] = Encoding.UTF8.GetBytes("{\"name\":\"antigravity\",\"version\":\"2.35.2\"}")
     }));

     string ideOrigText = "// synthetic IDE\nfunction check() { return resetIsTierGCPTos(),this.authService.isGoogleInternal; }\n";
     File.WriteAllText(idePath, ideOrigText, new UTF8Encoding(false));
     File.WriteAllText(idePkgPath, "{\"name\":\"antigravity-ide\",\"version\":\"2.35.2\"}");

     byte[] agyAnchor = new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x11, 0x22, 0x33, 0x44, 0x80, 0x78, 0x08, 0x00, 0x0F, 0x85, 0x55, 0x66, 0x77, 0x88 };
     byte[] agyOrig = BuildSyntheticPe(0x8664, agyAnchor);
     File.WriteAllBytes(agyPath, agyOrig);
     File.WriteAllText(agyVerPath, "{\"version\":\"1.5.16\"}");

     var scanOpts = new PatchScanOptions { FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false };
     var execOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false,
      CacheRootsOverride = new[] { cacheRoot }
     };

     var scans = PatchScanner.Scan(scanOpts);
     var lsScan = scans.Single(s => s.TargetId == PatchTargetId.Antigravity);
     var ideScan = scans.Single(s => s.TargetId == PatchTargetId.AntigravityIde);
     var agyScan = scans.Single(s => s.TargetId == PatchTargetId.CliAgy);

     Check(lsScan.State == PatchState.Unpatched && lsScan.Version == "2.35.2" && lsScan.VersionSource == "AsarHeader" && lsScan.CanApply,
      "patcher built-in Antigravity: x64 language_server + ASAR 2.35.2 detected as Unpatched (Patch available)");
     Check(ideScan.State == PatchState.Unpatched && ideScan.Version == "2.35.2" && ideScan.VersionSource == "PackageJson" && ideScan.CanApply,
      "patcher built-in AntigravityIde: regex JS anchor + package.json 2.35.2 detected as Unpatched");
     Check(agyScan.State == PatchState.Unpatched && agyScan.Version == "1.5.16" && agyScan.VersionSource == "AgyVersionJson" && agyScan.CanApply,
      "patcher built-in CliAgy: .gemini/bin/agy.exe + agy.version.json 1.5.16 detected as Unpatched");

     // Apply + verify + restore for all 3 targets under BuiltIn catalog.
     var lsDry = PatchExecutor.PreviewDryRun(PatchTargetId.Antigravity, "antigravity-ls-region-x64", execOpts);
     Check(lsDry.Success && lsDry.Hunks.Length == 1 && lsDry.PredictedSize == lsDry.OriginalSize,
      "patcher built-in Antigravity dry-run: 1 hunk, exact length invariant");
     var lsApply = PatchExecutor.Apply(PatchTargetId.Antigravity, "antigravity-ls-region-x64", lsScan.CurrentSha256, execOpts);
     Check(lsApply.Success && lsApply.ResultingState == PatchState.Patched &&
           PatchScanner.ScanTarget(PatchTargetId.Antigravity, scanOpts).State == PatchState.Patched,
      "patcher built-in Antigravity apply: Patched and re-scan verified");
     var lsRestore = PatchExecutor.Restore(PatchTargetId.Antigravity, execOpts);
     Check(lsRestore.Success && File.ReadAllBytes(lsPath).SequenceEqual(lsOrig),
      "patcher built-in Antigravity restore: exact original bytes restored");

     var ideApply = PatchExecutor.Apply(PatchTargetId.AntigravityIde, "antigravity-ide-region-js", ideScan.CurrentSha256, execOpts);
     Check(ideApply.Success && ideApply.CacheCleared &&
           File.ReadAllText(idePath).Contains("resetIsTierGCPTos(),true") &&
           !File.ReadAllText(idePath).Contains("isGoogleInternal"),
      "patcher built-in AntigravityIde apply: regex replaces isGoogleInternal and clears Electron cache");
     var ideRestore = PatchExecutor.Restore(PatchTargetId.AntigravityIde, execOpts);
     Check(ideRestore.Success && File.ReadAllText(idePath) == ideOrigText,
      "patcher built-in AntigravityIde restore: exact original JS restored");

     var agyApply = PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-cli-eligibility-x64", agyScan.CurrentSha256, execOpts);
     Check(agyApply.Success && PatchScanner.ScanTarget(PatchTargetId.CliAgy, scanOpts).State == PatchState.Patched,
      "patcher built-in CliAgy apply: Patched and re-scan verified");
     var agyRestore = PatchExecutor.Restore(PatchTargetId.CliAgy, execOpts);
     Check(agyRestore.Success && File.ReadAllBytes(agyPath).SequenceEqual(agyOrig),
      "patcher built-in CliAgy restore: exact original bytes restored");

     // Fail-closed checks: ARM64 PE fails closed, old version fails closed.
     File.WriteAllBytes(agyPath, BuildSyntheticPe(0xAA64, agyAnchor));
     var arm64Scan = PatchScanner.ScanTarget(PatchTargetId.CliAgy, scanOpts);
     Check(arm64Scan.State == PatchState.IncompatibleVersion && !arm64Scan.CanApply,
      "patcher built-in fail-closed: ARM64 PE does not falsely match x64 rule");

     File.WriteAllText(idePkgPath, "{\"name\":\"antigravity-ide\",\"version\":\"2.1.0\"}");
     var oldIdeScan = PatchScanner.ScanTarget(PatchTargetId.AntigravityIde, scanOpts);
     Check(oldIdeScan.State == PatchState.IncompatibleVersion && oldIdeScan.ReasonCode == PatcherCodes.VersionMismatch && !oldIdeScan.CanApply,
      "patcher built-in fail-closed: older Antigravity IDE version (2.1.0 < 2.5.5) reports VersionMismatch");
    }

    // 13. TabPatch Round 2 UI layout: middle-elided path preserves filename, smart action card height, zero overflow across 96-192 DPI.
    {
     using var font = Theme.F(7.8f);
     string longPath = @"C:\Users\user\AppData\Local\Programs\Antigravity\resources\bin\language_server.exe";
     string compact = MainForm.CompactPatchPathForTest(longPath, font, 316);
     Check(compact.EndsWith(@"\language_server.exe", StringComparison.OrdinalIgnoreCase) &&
           compact.Contains("…") &&
           System.Windows.Forms.TextRenderer.MeasureText(compact, font, System.Drawing.Size.Empty, System.Windows.Forms.TextFormatFlags.SingleLine | System.Windows.Forms.TextFormatFlags.NoPrefix | System.Windows.Forms.TextFormatFlags.NoPadding).Width <= 316,
      "patcher UI: middle-elided path preserves filename and fits card width (" + compact + ")");

     using var form = new MainForm(true);
     form.Show();
     System.Windows.Forms.Application.DoEvents();
     form.SelectTab(2);
     System.Windows.Forms.Application.DoEvents();
     foreach (int dpi in new[] { 96, 144, 192 }) {
      UiSurfaceCheck.ChangeDpi(form, dpi);
      System.Windows.Forms.Application.DoEvents();
      var probs = form.ScaleProblems();
      Check(!probs.Any(p => p.Contains("TabPatch")), "patcher UI: TabPatch scale checks pass at " + dpi + " DPI");
     }
     form.Close();
    }

    // 14. External modification without vault backup + Version==null fail-closed + duplicate agy.exe + Authenticode state.
    {
     string fx = Path.Combine(root, "t14-external-ver");
     string vault = Path.Combine(root, "v14");
     string lsPath = Path.Combine(fx, "Antigravity", "resources", "bin", "language_server.exe");
     string asarPath = Path.Combine(fx, "Antigravity", "resources", "app.asar");
     string agyUnversioned = Path.Combine(fx, "agy", "agy.exe");
     string agyVersioned = Path.Combine(fx, ".gemini", "bin", "agy.exe");
     string agyVerJson = Path.Combine(fx, ".gemini", "bin", "agy.version.json");
     Directory.CreateDirectory(Path.GetDirectoryName(lsPath));
     Directory.CreateDirectory(Path.GetDirectoryName(agyUnversioned));
     Directory.CreateDirectory(Path.GetDirectoryName(agyVersioned));

     byte[] BuildPe(byte[] payload) {
      byte[] pe = new byte[0x100 + payload.Length];
      pe[0] = 0x4D; pe[1] = 0x5A;
      BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
      pe[0x80] = 0x50; pe[0x81] = 0x45;
      BitConverter.GetBytes((ushort)0x8664).CopyTo(pe, 0x84);
      Buffer.BlockCopy(payload, 0, pe, 0x100, payload.Length);
      return pe;
     }

     // Externally patched Antigravity binary (already has C6 40 08 01 90 90) with NO AGDNS vault entry/backup.
     byte[] extPatchedLs = BuildPe(new byte[] { 0xC6, 0x40, 0x08, 0x01, 0x90, 0x90, 0x48, 0x8B, 0x54, 0x24, 0x70, 0x48, 0x89, 0x50, 0x60 });
     File.WriteAllBytes(lsPath, extPatchedLs);
     File.WriteAllBytes(asarPath, BuildSyntheticAsar(new Dictionary<string, byte[]> {
      ["package.json"] = Encoding.UTF8.GetBytes("{\"name\":\"antigravity\",\"version\":\"2.35.2\"}")
     }));

     // Duplicate agy.exe: unversioned copy + versioned copy; and Version==null fail-closed check.
     byte[] agyAnchor = new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x11, 0x22, 0x33, 0x44, 0x80, 0x78, 0x08, 0x00, 0x0F, 0x85, 0x55, 0x66, 0x77, 0x88 };
     File.WriteAllBytes(agyUnversioned, BuildPe(agyAnchor));
     File.WriteAllBytes(agyVersioned, BuildPe(agyAnchor));
     File.WriteAllText(agyVerJson, "{\"version\":\"1.5.16\"}");

     var scanOpts14 = new PatchScanOptions { FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false };
     var extScan = PatchScanner.ScanTarget(PatchTargetId.Antigravity, scanOpts14);
     Check(extScan.State == PatchState.ExternalPatch &&
           extScan.ReasonCode == PatcherCodes.ExternalPatchDetected &&
           !extScan.HasVaultBackup &&
           !extScan.CanApply &&
           !extScan.CanRestore &&
           extScan.SignatureState == PatchSignatureState.NotSigned,
      "patcher external-patch: externally modified binary without vault backup is ExternalPatch (not Patched) and unsigned");

     var extApply = PatchExecutor.Apply(PatchTargetId.Antigravity, "antigravity-ls-region-x64", null,
      new PatchExecutionOptions { FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false });
     Check(!extApply.Success &&
           extApply.ResultingState == PatchState.ExternalPatch &&
           extApply.ReasonCode == PatcherCodes.ExternalPatchDetected &&
           !File.Exists(Path.Combine(vault, "patcher-journal.json")) &&
           (!Directory.Exists(Path.Combine(vault, "backups")) || Directory.GetFiles(Path.Combine(vault, "backups")).Length == 0) &&
           PatchScanner.ScanTarget(PatchTargetId.Antigravity, scanOpts14).State == PatchState.ExternalPatch,
      "patcher external-patch: Apply refuses to masquerade external patch as AGDNS Patched");

     var dupAgyScan = PatchScanner.ScanTarget(PatchTargetId.CliAgy, scanOpts14);
     Check(dupAgyScan.State == PatchState.Unpatched &&
           dupAgyScan.Version == "1.5.16" &&
           string.Equals(dupAgyScan.TargetPath, Path.GetFullPath(agyVersioned), StringComparison.OrdinalIgnoreCase) &&
           !dupAgyScan.AdditionalPaths.IsDefaultOrEmpty &&
           dupAgyScan.AdditionalPaths.Length == 1,
      "patcher duplicate agy: prefers versioned .gemini/bin/agy.exe and exposes AdditionalPaths");

     // Remove versioned agy.exe so only Version==null copy remains -> BuiltIn rule must fail closed!
     File.Delete(agyVersioned);
     var nullVerScan = PatchScanner.ScanTarget(PatchTargetId.CliAgy, scanOpts14);
     Check(nullVerScan.State == PatchState.IncompatibleVersion &&
           !nullVerScan.CanApply &&
           !nullVerScan.CanDryRun &&
           !PatchRuleCatalog.IsVersionCompatible(PatchRuleCatalog.BuiltIn.Find("agy-cli-eligibility-x64"), null, out _),
      "patcher version-null: BuiltIn rules fail closed when app version cannot be determined");

     string scanJson = System.Text.Json.JsonSerializer.Serialize(PatchScanner.Scan(scanOpts14), PatcherJson.Options);
     Check(!string.IsNullOrEmpty(scanJson) && System.Text.RegularExpressions.Regex.IsMatch(scanJson, "\"AdditionalPaths\"\\s*:\\s*\\[\\]"),
      "patcher json: PatchTargetStatus with NotInstalled serializes AdditionalPaths without default ImmutableArray crash");
    }

    // 15. Manual path selection (ResolveUserTargetPath) + TargetPathOverride across Scan/Apply/Restore/CLI.
    {
     string fx = Path.Combine(root, "t15-custom-path");
     string vault = Path.Combine(root, "v15");
     string primaryAgy = Path.Combine(fx, ".gemini", "bin", "agy.exe");
     string customDir = Path.Combine(root, "custom-agy-dir");
     string customAgy = Path.Combine(customDir, "agy.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(primaryAgy));
     Directory.CreateDirectory(customDir);

     byte[] BuildPe15(byte[] payload) {
      byte[] pe = new byte[0x100 + payload.Length];
      pe[0] = 0x4D; pe[1] = 0x5A;
      BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
      pe[0x80] = 0x50; pe[0x81] = 0x45;
      BitConverter.GetBytes((ushort)0x8664).CopyTo(pe, 0x84);
      Buffer.BlockCopy(payload, 0, pe, 0x100, payload.Length);
      return pe;
     }

     byte[] agyOrig = BuildPe15(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x11, 0x22, 0x33, 0x44, 0x80, 0x78, 0x08, 0x00, 0x0F, 0x85, 0x55, 0x66, 0x77, 0x88 });
     File.WriteAllBytes(primaryAgy, agyOrig);
     File.WriteAllText(Path.Combine(fx, ".gemini", "bin", "agy.version.json"), "{\"version\":\"1.5.16\"}");
     File.WriteAllBytes(customAgy, agyOrig);
     File.WriteAllText(Path.Combine(customDir, "agy.version.json"), "{\"version\":\"1.5.16\"}");

     Check(PatchScanner.ResolveUserTargetPath(PatchTargetId.CliAgy, customAgy, out string resFile, out _) &&
           string.Equals(resFile, Path.GetFullPath(customAgy), StringComparison.OrdinalIgnoreCase),
      "patcher custom-path: ResolveUserTargetPath accepts direct target file");
     Check(PatchScanner.ResolveUserTargetPath(PatchTargetId.CliAgy, customDir, out string resDir, out _) &&
           string.Equals(resDir, Path.GetFullPath(customAgy), StringComparison.OrdinalIgnoreCase),
      "patcher custom-path: ResolveUserTargetPath locates binary inside chosen directory");
     string wrongFile = Path.Combine(customDir, "other.exe");
     File.WriteAllBytes(wrongFile, agyOrig);
     Check(!PatchScanner.ResolveUserTargetPath(PatchTargetId.CliAgy, wrongFile, out _, out _),
      "patcher custom-path: rejects wrong executable filename");

     var customScan = PatchScanner.ScanTarget(PatchTargetId.CliAgy, new PatchScanOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, TargetPathOverride = customAgy
     });
     Check(customScan.State == PatchState.Unpatched &&
           customScan.IsCustomPath &&
           string.Equals(customScan.TargetPath, Path.GetFullPath(customAgy), StringComparison.OrdinalIgnoreCase) &&
           customScan.SignatureMatched,
      "patcher custom-path: TargetPathOverride scans custom copy and sets IsCustomPath=true");

     string origPrimarySha = PatcherNativeIo.Sha256Hex(File.ReadAllBytes(primaryAgy));
     var customExecOpts = new PatchExecutionOptions {
      FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, TargetPathOverride = customAgy
     };
     var appliedCustom = PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-cli-eligibility-x64", null, customExecOpts);
     Check(appliedCustom.Success &&
           string.Equals(appliedCustom.TargetPath, Path.GetFullPath(customAgy), StringComparison.OrdinalIgnoreCase) &&
           PatcherNativeIo.Sha256Hex(File.ReadAllBytes(primaryAgy)) == origPrimarySha,
      "patcher custom-path: Apply modifies selected copy only and leaves primary untouched");

     string cliStdout;
     int cliExit;
     var cliWriter = new StringWriter();
     var prevOut = Console.Out;
     try {
      Console.SetOut(cliWriter);
      bool handled = PatcherCli.TryHandle(new[] {
       "--patcher-scan", "--patcher-test-root", fx, "--patcher-vault", vault, "--target-path", customAgy
      }, out cliExit);
      cliStdout = cliWriter.ToString();
      Check(handled && cliExit == 0 && cliStdout.Contains("IsCustomPath") && cliStdout.Contains("Patched"),
       "patcher custom-path: CLI --target-path scans overridden path");
     } finally {
      Console.SetOut(prevOut);
     }

     var restoredCustom = PatchExecutor.Restore(PatchTargetId.CliAgy, customExecOpts);
     Check(restoredCustom.Success && File.ReadAllBytes(customAgy).SequenceEqual(agyOrig),
      "patcher custom-path: Restore reverts overridden copy cleanly");
    }

    // 16. Auto-update to a newer unpatched compatible build unlocks re-applying cleanly.
    {
     string fx = Path.Combine(root, "t16-autoupdate");
     string vault = Path.Combine(root, "v16");
     string agyPath = Path.Combine(fx, ".gemini", "bin", "agy.exe");
     string verPath = Path.Combine(fx, ".gemini", "bin", "agy.version.json");
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));

     byte[] BuildPe16(byte marker) {
      byte[] pe = new byte[0x120];
      pe[0] = 0x4D; pe[1] = 0x5A;
      BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
      pe[0x80] = 0x50; pe[0x81] = 0x45;
      BitConverter.GetBytes((ushort)0x8664).CopyTo(pe, 0x84);
      byte[] anchor = new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x11, 0x22, 0x33, 0x44, 0x80, 0x78, 0x08, 0x00, 0x0F, 0x85, 0x55, 0x66, 0x77, 0x88 };
      Buffer.BlockCopy(anchor, 0, pe, 0x100, anchor.Length);
      pe[0x11F] = marker;
      return pe;
     }

     File.WriteAllBytes(agyPath, BuildPe16(0x01));
     File.WriteAllText(verPath, "{\"version\":\"1.5.16\"}");
     var execOpts = new PatchExecutionOptions { FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false };
     var scanOpts = new PatchScanOptions { FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false };

     var firstApply = PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-cli-eligibility-x64", null, execOpts);
     Check(firstApply.Success, "patcher auto-update: initial v1.5.16 patched");
     var journal16 = new PatchJournal(vault);
     string oldOrigHash = journal16.ReadSnapshotReadOnly().Document.Entries.First(e => e.TargetId == PatchTargetId.CliAgy).OrigHash;
     string oldBackupPath = journal16.BackupPathFor(oldOrigHash);

     // App updates to v1.5.17 cleanly (unpatched binary matching compatible rule).
     File.WriteAllBytes(agyPath, BuildPe16(0x02));
     File.WriteAllText(verPath, "{\"version\":\"1.5.17\"}");

     var scanAfterUpdate = PatchScanner.ScanTarget(PatchTargetId.CliAgy, scanOpts);
     Check(scanAfterUpdate.State == PatchState.Unpatched &&
           scanAfterUpdate.UpdatedSinceLastPatch &&
           scanAfterUpdate.CanApply &&
           !scanAfterUpdate.CanRestore &&
           !scanAfterUpdate.HasVaultBackup,
      "patcher auto-update: compatible new unpatched build reports Unpatched + UpdatedSinceLastPatch + CanApply=true");

     var secondApply = PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-cli-eligibility-x64", null, execOpts);
     string newOrigHash = journal16.ReadSnapshotReadOnly().Document.Entries.First(e => e.TargetId == PatchTargetId.CliAgy).OrigHash;
     string newBackupPath = journal16.BackupPathFor(newOrigHash);
     Check(secondApply.Success &&
           secondApply.ResultingState == PatchState.Patched &&
           File.Exists(oldBackupPath) &&
           File.Exists(newBackupPath) &&
           newOrigHash != oldOrigHash,
      "patcher auto-update: re-apply succeeds on new build and preserves prior backup");
    }

    // 17. ExternalPatch with verified/stale/already-patched .agybak sidecars + Version==null external detection.
    {
     string fx = Path.Combine(root, "t17-sidecar");
     string vault = Path.Combine(root, "v17");
     string agyPath = Path.Combine(fx, "agy", "agy.exe");
     string bakPath = agyPath + ".agybak";
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));

     byte[] BuildPe17(byte[] payload) {
      byte[] pe = new byte[0x120];
      pe[0] = 0x4D; pe[1] = 0x5A;
      BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
      pe[0x80] = 0x50; pe[0x81] = 0x45;
      BitConverter.GetBytes((ushort)0x8664).CopyTo(pe, 0x84);
      Buffer.BlockCopy(payload, 0, pe, 0x100, payload.Length);
      return pe;
     }

     // Unpatched and externally patched PE payloads with NO agy.version.json (Version == null).
     // agy-cli-eligibility-x64 replaces offset 9 (80 78 08 00 -> 48 85 C0 90).
     byte[] agyOrig = BuildPe17(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x11, 0x22, 0x33, 0x44, 0x80, 0x78, 0x08, 0x00, 0x0F, 0x85, 0x55, 0x66, 0x77, 0x88 });
     byte[] agyPatched = BuildPe17(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x11, 0x22, 0x33, 0x44, 0x48, 0x85, 0xC0, 0x90, 0x0F, 0x85, 0x55, 0x66, 0x77, 0x88 });
     File.WriteAllBytes(agyPath, agyPatched);
     File.WriteAllBytes(bakPath, agyOrig);

     var scanOpts17 = new PatchScanOptions { FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false };
     var execOpts17 = new PatchExecutionOptions { FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false };

     var scanVerified = PatchScanner.ScanTarget(PatchTargetId.CliAgy, scanOpts17);
     Check(scanVerified.State == PatchState.ExternalPatch &&
           scanVerified.SignatureMatched &&
           scanVerified.Architecture == "x64" &&
           scanVerified.ExternalBackupState == PatchExternalBackupState.VerifiedOriginal &&
           scanVerified.CanRestore &&
           scanVerified.CanInspect &&
           !scanVerified.CanApply,
      "patcher sidecar: unversioned externally patched binary + valid .agybak detects ExternalPatch + VerifiedOriginal + CanRestore=true");

     var dryExt = PatchExecutor.PreviewDryRun(PatchTargetId.CliAgy, null, execOpts17);
     Check(dryExt.Success &&
           dryExt.IsAlreadyPatched &&
           dryExt.SignatureMatched &&
           dryExt.ExternalBackupState == PatchExternalBackupState.VerifiedOriginal,
      "patcher sidecar: PreviewDryRun works on ExternalPatch and reports already-patched signature");

     // Stale/mismatched .agybak must fail closed.
     byte[] staleBak = (byte[])agyOrig.Clone();
     staleBak[0x11E] = 0x7F;
     File.WriteAllBytes(bakPath, staleBak);
     var scanStale = PatchScanner.ScanTarget(PatchTargetId.CliAgy, scanOpts17);
     var restoreStale = PatchExecutor.Restore(PatchTargetId.CliAgy, execOpts17);
     Check(scanStale.ExternalBackupState == PatchExternalBackupState.StaleOrMismatched &&
           !scanStale.CanRestore &&
           !restoreStale.Success,
      "patcher sidecar: mismatched .agybak reports StaleOrMismatched and Restore refuses");

     // Already-patched .agybak must also refuse Restore.
     File.WriteAllBytes(bakPath, agyPatched);
     var scanBakPatched = PatchScanner.ScanTarget(PatchTargetId.CliAgy, scanOpts17);
     Check(scanBakPatched.ExternalBackupState == PatchExternalBackupState.AlreadyPatched && !scanBakPatched.CanRestore,
      "patcher sidecar: already-patched .agybak reports AlreadyPatched and CanRestore=false");

     // Restore valid original .agybak.
     File.WriteAllBytes(bakPath, agyOrig);
     var restoredExt = PatchExecutor.Restore(PatchTargetId.CliAgy, execOpts17);
     Check(restoredExt.Success &&
           restoredExt.BeforeSha256 == PatcherNativeIo.Sha256Hex(agyPatched) &&
           restoredExt.AfterSha256 == PatcherNativeIo.Sha256Hex(agyOrig) &&
           File.ReadAllBytes(agyPath).SequenceEqual(agyOrig),
      "patcher sidecar: Restore reverts externally patched binary from verified .agybak");

     // Verify Version==null after restore (unpatched) still fails closed as IncompatibleVersion.
     var postRestoreScan = PatchScanner.ScanTarget(PatchTargetId.CliAgy, scanOpts17);
     Check(postRestoreScan.State == PatchState.IncompatibleVersion &&
           postRestoreScan.SignatureMatched &&
           !postRestoreScan.CanApply,
      "patcher sidecar: unpatched unversioned binary fails closed as IncompatibleVersion with SignatureMatched=true");

     // Effective vault resolution: user-writable target uses UserVaultRoot when MachineVaultRoot is not writable by non-admin.
     string effVault = PatchJournal.ResolveEffectiveVaultRoot(null, agyPath);
     bool expectedUserVault = !Program.IsAdmin() && !PatchJournal.CanWriteVaultWithoutElevation(PatchJournal.DefaultVaultRoot);
     Check(string.Equals(effVault, expectedUserVault ? PatchJournal.UserVaultRoot : PatchJournal.DefaultVaultRoot, StringComparison.OrdinalIgnoreCase),
      "patcher vault: ResolveEffectiveVaultRoot picks UserVaultRoot for user-writable targets when ProgramData vault is read-only");
    }

    // 18. TabPatch RU & EN scale checks across 96/120/144/192 DPI with no overflow or untranslated strings.
    {
     bool savedEn = L.En;
     try {
      foreach (bool en in new[] { false, true }) {
       L.En = en;
       using var form = new MainForm(true);
       form.Show();
       System.Windows.Forms.Application.DoEvents();
       form.SelectTab(2);
       System.Windows.Forms.Application.DoEvents();
       foreach (int dpi in new[] { 96, 120, 144, 192 }) {
        UiSurfaceCheck.ChangeDpi(form, dpi);
        System.Windows.Forms.Application.DoEvents();
        var probs = form.ScaleProblems();
        Check(!probs.Any(p => p.Contains("TabPatch")) && form.PatchDetailsAlwaysExpandedForTest,
         "patcher UI: TabPatch scale checks and always-expanded technical details pass (" + (en ? "EN" : "RU") + ", " + dpi + " DPI)");
       }
       form.Close();
      }
     } finally {
      L.En = savedEn;
     }
    }
    // 19. Elevated CLI argument builder emits --patcher-elevated-* and passes PatcherCli.Validate.
    {
     string opId = Guid.NewGuid().ToString("N");
     var notAfter = DateTimeOffset.UtcNow.AddSeconds(30);
     string applyArgs = PatchExecutor.BuildElevatedArgs("patcher-apply", PatchTargetId.CliAgy, "agy-cli-eligibility-x64", new string('a', 64), @"C:\Program Files\agy\agy.exe", opId, notAfter, @"C:\ProgramData\vault", @"C:\Users\u\pending");
     Check(applyArgs.StartsWith("--patcher-elevated-apply ", StringComparison.Ordinal), "patcher elevated args: apply uses --patcher-elevated-apply");
     string restoreArgs = PatchExecutor.BuildElevatedArgs("patcher-restore", PatchTargetId.CliAgy, null, null, @"C:\Program Files\agy\agy.exe", opId, notAfter, @"C:\ProgramData\vault", @"C:\Users\u\pending");
     Check(restoreArgs.StartsWith("--patcher-elevated-restore ", StringComparison.Ordinal), "patcher elevated args: restore uses --patcher-elevated-restore");
     PatcherCli.Validate(new[] { "--patcher-elevated-apply", "CliAgy", "--operation-id", opId, "--not-after-ms", "123456", "--rule", "agy-cli-eligibility-x64" });
     PatcherCli.Validate(new[] { "--patcher-elevated-restore", "CliAgy", "--operation-id", opId, "--not-after-ms", "123456" });
     Check(true, "patcher elevated args: PatcherCli.Validate accepts both elevated commands");
    }
    // 20. Stale Restored v1 vault entry does not overwrite updated v2 binary when external .bak exists.
    {
     string fx = Path.Combine(root, "t20-stale-restored");
     string vault = Path.Combine(root, "v20");
     string agyPath = Path.Combine(fx, ".gemini", "bin", "agy.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));
     byte[] BuildPe20(byte[] payload) {
      byte[] pe = new byte[0x100 + payload.Length];
      pe[0] = 0x4D; pe[1] = 0x5A;
      BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
      pe[0x80] = 0x50; pe[0x81] = 0x45;
      BitConverter.GetBytes((ushort)0x8664).CopyTo(pe, 0x84);
      Buffer.BlockCopy(payload, 0, pe, 0x100, payload.Length);
      return pe;
     }
     byte[] v1Orig = BuildPe20(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x11, 0x22, 0x33, 0x44, 0x80, 0x78, 0x08, 0x00, 0x0F, 0x85, 0x55, 0x66, 0x77, 0x88 });
     File.WriteAllBytes(agyPath, v1Orig);
     File.WriteAllText(Path.Combine(fx, ".gemini", "bin", "agy.version.json"), "{\"version\":\"1.5.16\"}");
     var opts20 = new PatchExecutionOptions { FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, AllowElevation = false };
     Check(PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-cli-eligibility-x64", null, opts20).Success, "patcher t20: v1 apply");
     Check(PatchExecutor.Restore(PatchTargetId.CliAgy, opts20).Success, "patcher t20: v1 restore marks Restored");
     // Simulate auto-update to v2 + external patch (agy-cli-eligibility-x64 offset 9: 80 78 08 00 -> 48 85 C0 90) + external .bak
     byte[] v2Orig = BuildPe20(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0xAA, 0xBB, 0xCC, 0xDD, 0x80, 0x78, 0x08, 0x00, 0x0F, 0x85, 0xEE, 0xFF, 0x11, 0x22 });
     byte[] v2ExtPatched = BuildPe20(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0xAA, 0xBB, 0xCC, 0xDD, 0x48, 0x85, 0xC0, 0x90, 0x0F, 0x85, 0xEE, 0xFF, 0x11, 0x22 });
     File.WriteAllBytes(agyPath, v2ExtPatched);
     File.WriteAllBytes(agyPath + ".bak", v2Orig);
     var r20 = PatchExecutor.Restore(PatchTargetId.CliAgy, opts20);
     Check(r20.Success && File.ReadAllBytes(agyPath).SequenceEqual(v2Orig), "patcher t20: stale Restored v1 journal uses v2 external backup instead of overwriting with v1");
    }
    // 21. Convergence 002 regressions (AG-P0-07, AG-P1-16): Restore from Restoring/Failed phase, non-PE rejected for arch-specific rule, agy AllowMultiple=false.
    {
     string fx = Path.Combine(root, "t21-conv002");
     string vault = Path.Combine(root, "v21");
     string agyPath = Path.Combine(fx, ".gemini", "bin", "agy.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(agyPath));
     byte[] BuildPe21(byte[] payload) {
      byte[] pe = new byte[0x100 + payload.Length];
      pe[0] = 0x4D; pe[1] = 0x5A;
      BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
      pe[0x80] = 0x50; pe[0x81] = 0x45;
      BitConverter.GetBytes((ushort)0x8664).CopyTo(pe, 0x84);
      Buffer.BlockCopy(payload, 0, pe, 0x100, payload.Length);
      return pe;
     }
     byte[] orig21 = BuildPe21(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x01, 0x02, 0x03, 0x04, 0x80, 0x78, 0x08, 0x00, 0x0F, 0x85, 0x05, 0x06, 0x07, 0x08 });
     File.WriteAllBytes(agyPath, orig21);
     File.WriteAllText(Path.Combine(fx, ".gemini", "bin", "agy.version.json"), "{\"version\":\"1.5.16\"}");
     var opts21 = new PatchExecutionOptions { FixtureRoot = fx, VaultRoot = vault, IncludeHostPaths = false, AllowElevation = false };
     Check(PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-cli-eligibility-x64", null, opts21).Success, "patcher t21: initial apply");
     var j21 = new PatchJournal(vault);
     var snap1 = j21.ReadSnapshotReadOnly();
     j21.CommitCas(snap1, doc => { doc.Entries[0].Phase = "Restoring"; });
     var recRestoring = PatchExecutor.Restore(PatchTargetId.CliAgy, opts21);
     Check(recRestoring.Success && File.ReadAllBytes(agyPath).SequenceEqual(orig21), "patcher t21 AG-P0-07: Restore recovers from crashed Phase=Restoring");
     Check(PatchExecutor.Apply(PatchTargetId.CliAgy, "agy-cli-eligibility-x64", null, opts21).Success, "patcher t21: re-apply");
     var snap2 = j21.ReadSnapshotReadOnly();
     j21.CommitCas(snap2, doc => { doc.Entries[0].Phase = "Failed"; });
     var recFailed = PatchExecutor.Restore(PatchTargetId.CliAgy, opts21);
     Check(recFailed.Success && File.ReadAllBytes(agyPath).SequenceEqual(orig21), "patcher t21 AG-P0-07: Restore recovers from Phase=Failed");
     var agyRule = PatchRuleCatalog.BuiltIn.Find("agy-cli-eligibility-x64");
     Check(agyRule != null && !agyRule.ByteSites[0].AllowMultiple, "patcher t21 AG-P1-16: agy-cli-eligibility-x64 enforces AllowMultiple=false");
     byte[] nonPe = new byte[] { 0x00, 0x01, 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x01, 0x02, 0x03, 0x04, 0x80, 0x78, 0x08, 0x00, 0x0F, 0x85, 0x05, 0x06, 0x07, 0x08 };
     var nonPeEval = PatchRuleEvaluator.EvaluateBytesOnly(agyRule, nonPe);
     Check(!nonPeEval.Compatible, "patcher t21 AG-P1-16: non-PE binary rejected for x64 rule");
    }
    // 22. Final Hardening Patcher regressions: custom-path DetectVersion, multi-suffix external backup, target-scoped latch, launcher/x64 resolution, GoBuildInfo fallback.
    {
     string fx22 = Path.Combine(root, "t22-hardening");
     string ideJs = Path.Combine(fx22, "CustomIde", "resources", "app", "out", "main.js");
     Directory.CreateDirectory(Path.GetDirectoryName(ideJs));
     File.WriteAllText(Path.Combine(fx22, "CustomIde", "resources", "app", "package.json"), "{\"version\":\"1.22.0\"}");
     File.WriteAllText(ideJs, "const x = 1;\n");
     var custScan = PatchScanner.ScanTarget(PatchTargetId.AntigravityIde, new PatchScanOptions { IncludeHostPaths = false, TargetPathOverride = ideJs });
     Check(custScan.Version == "1.22.0" && custScan.VersionSource == "PackageJson",
      "patcher t22: custom path DetectVersion walks up to resources\\app\\package.json");

     // Multi-suffix external backup: stale .agybak alongside valid .bak must still find VerifiedOriginal.
     string agyDir22 = Path.Combine(fx22, "agy-multi");
     Directory.CreateDirectory(agyDir22);
     string agy22 = Path.Combine(agyDir22, "agy.exe");
     byte[] BuildPe22(byte[] payload) {
      byte[] pe = new byte[0x100 + payload.Length];
      pe[0] = 0x4D; pe[1] = 0x5A; BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
      pe[0x80] = 0x50; pe[0x81] = 0x45; BitConverter.GetBytes((ushort)0x8664).CopyTo(pe, 0x84);
      Buffer.BlockCopy(payload, 0, pe, 0x100, payload.Length);
      return pe;
     }
     byte[] orig22 = BuildPe22(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x10, 0x20, 0x30, 0x40, 0x80, 0x78, 0x08, 0x00, 0x0F, 0x85, 0x50, 0x60, 0x70, 0x80 });
     byte[] ext22 = BuildPe22(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84, 0x10, 0x20, 0x30, 0x40, 0x48, 0x85, 0xC0, 0x90, 0x0F, 0x85, 0x50, 0x60, 0x70, 0x80 });
     File.WriteAllBytes(agy22, ext22);
     File.WriteAllBytes(agy22 + ".bak", orig22);
     File.WriteAllBytes(agy22 + ".agybak", new byte[] { 1, 2, 3 });
     var (extSt22, extPath22, _) = PatchScanner.InspectExternalBackup(PatchTargetId.CliAgy, agy22, PatcherNativeIo.Sha256Hex(ext22), PatchState.ExternalPatch, PatchRuleCatalog.BuiltIn);
     Check(extSt22 == PatchExternalBackupState.VerifiedOriginal && extPath22 == agy22 + ".bak",
      "patcher t22: InspectExternalBackup continues past stale .agybak to find verified .bak");

     // Target-scoped pending latch does not poison unrelated targets.
     string pend22 = Path.Combine(fx22, "pending22");
     string rcpt22 = Path.Combine(fx22, "receipts22");
     string op22 = Guid.NewGuid().ToString("N");
     var past22 = DateTimeOffset.UtcNow.AddMinutes(-5);
     PatcherPendingLatch.Mark(op22, "patcher-apply", past22, pend22, targetId: PatchTargetId.CliAgy);
     Check(PatcherPendingLatch.Inspect(pend22, rcpt22, targetId: PatchTargetId.CliAgy) == PatcherPendingLatch.LatchState.Unresolved &&
           PatcherPendingLatch.Inspect(pend22, rcpt22, targetId: PatchTargetId.AntigravityIde) == PatcherPendingLatch.LatchState.None,
      "patcher t22: unresolved latch for CliAgy does not block AntigravityIde");
     PatcherPendingLatch.Clear(op22, pend22);

     // Antigravity launcher and language_server_windows_x64.exe resolution.
     string agApp22 = Path.Combine(fx22, "AgApp");
     string agLs22 = Path.Combine(agApp22, "resources", "bin", "language_server_windows_x64.exe");
     Directory.CreateDirectory(Path.GetDirectoryName(agLs22));
     File.WriteAllBytes(agLs22, orig22);
     string agLauncher22 = Path.Combine(agApp22, "Antigravity.exe");
     File.WriteAllBytes(agLauncher22, new byte[] { 0x4D, 0x5A });
     Check(PatchScanner.ResolveUserTargetPath(PatchTargetId.Antigravity, agLauncher22, out string resolvedLs22, out _) &&
           string.Equals(resolvedLs22, agLs22, StringComparison.OrdinalIgnoreCase),
      "patcher t22: selecting Antigravity.exe resolves resources\\bin\\language_server_windows_x64.exe");

     // Clean-room Go BuildInfo version fallback.
     string goBin22 = Path.Combine(fx22, "go_probe.exe");
     byte[] goBytes22 = Encoding.ASCII.GetBytes("MZ" + new string('\0', 64) + "? Go buildinf:\x08\x02\nmod\tgoogle.com/antigravity\tv1.9.4\t(devel)\n");
     goBytes22[66] = 0xFF;
     File.WriteAllBytes(goBin22, goBytes22);
     Check(PatchScanner.TryReadGoBuildInfoVersion(goBin22) == "1.9.4",
      "patcher t22: clean-room Go BuildInfo version fallback extracts module version");
    }
   } finally {
    try { Directory.Delete(root, recursive: true); } catch { }
   }
  }
 }
}
