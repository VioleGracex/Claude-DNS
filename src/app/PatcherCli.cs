using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AntigravityGeminiDns {
 public static class PatcherCli {
  static readonly Regex OpIdRegex = new Regex("^[a-f0-9]{32}$", RegexOptions.Compiled);

  static readonly HashSet<string> Commands = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
   "--patcher-scan",
   "--patcher-dry-run",
   "--patcher-apply",
   "--patcher-restore",
   "--patcher-elevated-apply",
   "--patcher-elevated-restore"
  };

  public static bool IsCommand(string[] args) =>
   args != null && args.Any(a => a.StartsWith("--patcher-", StringComparison.OrdinalIgnoreCase));

  public static void Validate(string[] args) {
   if (args == null || args.Length == 0 || !Commands.Contains(args[0])) {
    throw new ArgumentException("Unknown or misplaced patcher CLI command.");
   }
   string cmd = args[0].ToLowerInvariant();
   if (args.Skip(1).Any(a => Commands.Contains(a))) {
    throw new ArgumentException("Cannot combine multiple patcher commands.");
   }

   int i = 1;
   if (cmd == "--patcher-scan") {
    if (i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal)) {
     if (!PatchTargetCatalog.TryParseId(args[i], out _)) {
      throw new ArgumentException("Unknown patcher target: " + args[i]);
     }
     i++;
    }
   } else {
    if (i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)) {
     throw new ArgumentException(cmd + " requires a target (antigravity | ide | cli).");
    }
    if (!PatchTargetCatalog.TryParseId(args[i], out _)) {
     throw new ArgumentException("Unknown patcher target: " + args[i]);
    }
    i++;
   }

   bool hasRule = false;
   bool hasOpId = false;
   bool hasNotAfter = false;
   for (; i < args.Length; i++) {
    string flag = args[i];
    if (!flag.StartsWith("--", StringComparison.Ordinal)) {
     throw new ArgumentException("Unexpected positional argument: " + flag);
    }
    if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) {
     throw new ArgumentException("Missing value for " + flag);
    }
    string val = args[i + 1];
    switch (flag.ToLowerInvariant()) {
     case "--rule":
      hasRule = true;
      break;
     case "--target-path":
      if (string.IsNullOrWhiteSpace(val) || !Path.IsPathFullyQualified(val)) throw new ArgumentException("--target-path must be an absolute path.");
      break;
     case "--expected-hash":
      if (!Regex.IsMatch(val, "^[a-fA-F0-9]{64}$")) throw new ArgumentException("Invalid SHA-256 hash.");
      break;
     case "--patcher-vault":
     case "--patcher-pending-root":
     case "--patcher-rules":
      if (string.IsNullOrWhiteSpace(val)) throw new ArgumentException("Empty path value for " + flag);
#if !TESTS
      if (cmd == "--patcher-elevated-apply" || cmd == "--patcher-elevated-restore") {
       throw new ArgumentException("TEST_STAND_NOT_IN_RELEASE: " + flag + " is not permitted on elevated worker in release builds.");
      }
#endif
      break;
     case "--patcher-test-root":
#if !TESTS
      if (cmd != "--patcher-scan" && cmd != "--patcher-dry-run") {
       throw new ArgumentException("TEST_STAND_NOT_IN_RELEASE: --patcher-test-root mutation requires test build.");
      }
#endif
      if (cmd == "--patcher-elevated-apply" || cmd == "--patcher-elevated-restore") {
       throw new ArgumentException("Elevated worker cannot use --patcher-test-root.");
      }
      if (!Path.IsPathFullyQualified(val)) throw new ArgumentException("--patcher-test-root must be an absolute path.");
      break;
     case "--operation-id":
      if (!OpIdRegex.IsMatch(val)) throw new ArgumentException("Invalid --operation-id.");
      hasOpId = true;
      break;
     case "--not-after-ms":
      if (!long.TryParse(val, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)) {
       throw new ArgumentException("Invalid --not-after-ms.");
      }
      hasNotAfter = true;
      break;
     default:
      throw new ArgumentException("Unknown patcher option: " + flag);
    }
    i++;
   }

   if (cmd == "--patcher-apply" && !hasRule) {
    throw new ArgumentException("--patcher-apply requires --rule <id>.");
   }
   if (cmd == "--patcher-elevated-apply" || cmd == "--patcher-elevated-restore") {
    if (!hasOpId || !hasNotAfter) {
     throw new ArgumentException(cmd + " requires --operation-id and --not-after-ms.");
    }
    if (cmd == "--patcher-elevated-apply" && !hasRule) {
     throw new ArgumentException("--patcher-elevated-apply requires --rule <id>.");
    }
   }
  }

  public static bool TryHandle(string[] args, out int exitCode) {
   exitCode = 0;
   if (!IsCommand(args)) return false;

   try {
    Validate(args);
    string cmd = args[0].ToLowerInvariant();
    string testRoot = GetOption(args, "--patcher-test-root");
    string vaultRoot = GetOption(args, "--patcher-vault");
    string pendingRoot = GetOption(args, "--patcher-pending-root");
    string rulesFile = GetOption(args, "--patcher-rules");
    string ruleId = GetOption(args, "--rule");
    string targetPath = GetOption(args, "--target-path");
    string expectedHash = GetOption(args, "--expected-hash");

    PatchRuleCatalog catalog = PatchRuleCatalog.BuiltIn;
    if (!string.IsNullOrWhiteSpace(rulesFile)) {
     PatcherNativeIo.VerifyNoReparseInPath(rulesFile, allowMissingTail: false);
     if (new FileInfo(rulesFile).Length > 512 * 1024) throw new FormatException("Patcher rules file exceeds 512 KiB.");
     catalog = PatchRuleCatalog.FromJson(File.ReadAllText(rulesFile));
    }

    bool includeHost = string.IsNullOrWhiteSpace(testRoot);

    if (cmd == "--patcher-scan") {
     PatchTargetId scanTargetId = default;
     bool hasSingleTarget = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) && PatchTargetCatalog.TryParseId(args[1], out scanTargetId);
     if (hasSingleTarget) {
      var single = PatchScanner.ScanTarget(scanTargetId, new PatchScanOptions {
       FixtureRoot = testRoot,
       VaultRoot = vaultRoot,
       PendingRoot = pendingRoot,
       IncludeHostPaths = includeHost,
       Catalog = catalog,
       TargetPathOverride = targetPath
      });
      Console.WriteLine(JsonSerializer.Serialize(single, PatcherJson.Options));
      exitCode = 0;
      return true;
     }

     IReadOnlyDictionary<PatchTargetId, string> scanOverrides = null;
     string globalTargetOverride = targetPath;
     if (!string.IsNullOrWhiteSpace(targetPath)) {
      var inferred = new Dictionary<PatchTargetId, string>();
      foreach (var desc in PatchTargetCatalog.All) {
       if (PatchScanner.ResolveUserTargetPath(desc.Id, targetPath, out string resolved, out _)) {
        inferred[desc.Id] = resolved;
       }
      }
      if (inferred.Count > 0) {
       scanOverrides = inferred;
       globalTargetOverride = null;
      }
     }
     var statuses = PatchScanner.Scan(new PatchScanOptions {
      FixtureRoot = testRoot,
      VaultRoot = vaultRoot,
      PendingRoot = pendingRoot,
      IncludeHostPaths = includeHost,
      Catalog = catalog,
      TargetPathOverride = globalTargetOverride,
      TargetPathOverrides = scanOverrides
     });
     Console.WriteLine(JsonSerializer.Serialize(statuses, PatcherJson.Options));
     exitCode = 0;
     return true;
    }

    PatchTargetCatalog.TryParseId(args[1], out var targetId);
    var execOpts = new PatchExecutionOptions {
     FixtureRoot = testRoot,
     VaultRoot = vaultRoot,
     PendingRoot = pendingRoot,
     IncludeHostPaths = includeHost,
     AllowElevation = string.IsNullOrWhiteSpace(testRoot),
     Catalog = catalog,
     TargetPathOverride = targetPath
    };

    if (cmd == "--patcher-dry-run") {
     var plan = PatchExecutor.PreviewDryRun(targetId, ruleId, execOpts);
     Console.WriteLine(JsonSerializer.Serialize(plan, PatcherJson.Options));
     exitCode = plan.Success ? 0 : 1;
     return true;
    }

    if (cmd == "--patcher-apply") {
     var result = PatchExecutor.ApplyAsync(targetId, ruleId, expectedHash, execOpts).GetAwaiter().GetResult();
     Console.WriteLine(JsonSerializer.Serialize(result, PatcherJson.Options));
     exitCode = ExitCodeFor(result);
     return true;
    }

    if (cmd == "--patcher-restore") {
     var result = PatchExecutor.RestoreAsync(targetId, execOpts).GetAwaiter().GetResult();
     Console.WriteLine(JsonSerializer.Serialize(result, PatcherJson.Options));
     exitCode = ExitCodeFor(result);
     return true;
    }

    if (cmd == "--patcher-elevated-apply" || cmd == "--patcher-elevated-restore") {
     exitCode = RunElevatedWorker(cmd, targetId, ruleId, expectedHash, args, execOpts);
     return true;
    }

    exitCode = 1;
    return true;
   } catch (Exception ex) {
    Console.Error.WriteLine("PATCHER_ERROR: " + ex.Message);
    exitCode = 1;
    return true;
   }
  }

  static int RunElevatedWorker(
   string cmd,
   PatchTargetId targetId,
   string ruleId,
   string expectedHash,
   string[] args,
   PatchExecutionOptions options
  ) {
   string opId = GetOption(args, "--operation-id");
   long notAfterMs = long.Parse(GetOption(args, "--not-after-ms"), System.Globalization.CultureInfo.InvariantCulture);
   string action = cmd == "--patcher-elevated-apply" ? "patcher-apply" : "patcher-restore";
   var journal = new PatchJournal(options.VaultRoot);

   if (!Program.IsAdmin()) {
    var denied = PatchExecutor.Fail(targetId, PatchState.Unpatched, PatcherCodes.ElevationRequired, L.T("Требуются права администратора."), null, ruleId, null);
    Console.WriteLine(JsonSerializer.Serialize(denied, PatcherJson.Options));
    return 1;
   }

   var prior = PatcherPendingLatch.Inspect(options.PendingRoot, journal.ReceiptsDirectory, omitId: opId, targetId: targetId);
   if (prior == PatcherPendingLatch.LatchState.Busy ||
       (prior == PatcherPendingLatch.LatchState.Unresolved && action != "patcher-restore")) {
    using var refusedSession = PatcherPendingLatch.ReceiptSession.Begin(opId, action, journal, options.PendingRoot);
    var refused = PatchExecutor.Fail(
     targetId, PatchState.RecoveryNeeded,
     prior == PatcherPendingLatch.LatchState.Busy ? PatcherCodes.PendingOperationInProgress : PatcherCodes.PendingOperationUnresolved,
     L.T("Операция отклонена из-за другой незавершённой задачи патчера."), null, ruleId, null
    );
    refusedSession.Finish(1, refused);
    Console.WriteLine(JsonSerializer.Serialize(refused, PatcherJson.Options));
    return 1;
   }

   using var session = PatcherPendingLatch.ReceiptSession.Begin(opId, action, journal, options.PendingRoot);
   if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > notAfterMs) {
    var expired = PatchExecutor.Fail(targetId, PatchState.Unpatched, PatcherCodes.ElevationExpired,
     L.T("Срок подтверждения UAC истёк; изменения не выполнялись."), null, ruleId, null);
    session.Finish(1, expired);
    Console.WriteLine(JsonSerializer.Serialize(expired, PatcherJson.Options));
    return 1;
   }

   options.AdmittedReceipt = session;
   var result = action == "patcher-apply"
    ? PatchExecutor.Apply(targetId, ruleId, expectedHash, options)
    : PatchExecutor.Restore(targetId, options);
   int code = ExitCodeFor(result);
   session.Finish(code, result);
   Console.WriteLine(JsonSerializer.Serialize(result, PatcherJson.Options));
   return code;
  }

  static int ExitCodeFor(PatchOperationResult result) {
   if (result.Success) return 0;
   if (result.ReasonCode == PatcherCodes.ElevationCancelled) return 1223;
   if (result.ReasonCode == PatcherCodes.ElevationTimeout) return 1460;
   return 1;
  }

  static string GetOption(string[] args, string flag) {
   for (int i = 1; i < args.Length - 1; i++) {
    if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
   }
   return null;
  }
 }
}
