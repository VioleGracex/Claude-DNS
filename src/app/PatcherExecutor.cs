using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public sealed class PatchExecutionOptions {
  public string FixtureRoot { get; init; }
  public string VaultRoot { get; init; }
  public string PendingRoot { get; init; }
  public string ReceiptRoot { get; init; }
  public string[] CacheRootsOverride { get; init; }
  public bool IncludeHostPaths { get; init; } = true;
  public bool AllowElevation { get; init; } = true;
  public PatchRuleCatalog Catalog { get; init; }
  public TimeSpan LockTimeout { get; init; } = TimeSpan.FromMilliseconds(200);
  public string TargetPathOverride { get; init; }
  public IReadOnlyDictionary<PatchTargetId, string> TargetPathOverrides { get; init; }
  internal Func<string, bool> BeforeReplaceTestHook { get; init; }
  internal Action<PatchJournal, PatchJournalEntry> BeforeAtomicReplaceTestHook { get; init; }
  internal PatcherPendingLatch.ReceiptSession AdmittedReceipt { get; set; }

  internal string GetTargetPathOverride(PatchTargetId id) {
   if (!string.IsNullOrWhiteSpace(TargetPathOverride)) return TargetPathOverride;
   if (TargetPathOverrides != null && TargetPathOverrides.TryGetValue(id, out string p) && !string.IsNullOrWhiteSpace(p)) return p;
   return null;
  }
 }

 public static class PatchExecutor {
  static readonly TimeSpan ElevationDeadline = TimeSpan.FromSeconds(45);

  static PatchExecutionOptions WithVaultRoot(PatchExecutionOptions options, string vaultRoot) => new PatchExecutionOptions {
   FixtureRoot = options.FixtureRoot,
   VaultRoot = vaultRoot,
   PendingRoot = options.PendingRoot,
   ReceiptRoot = options.ReceiptRoot ?? (string.IsNullOrWhiteSpace(vaultRoot) ? null : Path.Combine(vaultRoot, "receipts")),
   CacheRootsOverride = options.CacheRootsOverride,
   IncludeHostPaths = options.IncludeHostPaths,
   AllowElevation = options.AllowElevation,
   Catalog = options.Catalog,
   LockTimeout = options.LockTimeout,
   TargetPathOverride = options.TargetPathOverride,
   TargetPathOverrides = options.TargetPathOverrides,
   BeforeReplaceTestHook = options.BeforeReplaceTestHook,
   BeforeAtomicReplaceTestHook = options.BeforeAtomicReplaceTestHook
  };

  static PatchScanOptions ToScanOptions(PatchExecutionOptions options) => new PatchScanOptions {
   FixtureRoot = options.FixtureRoot,
   VaultRoot = options.VaultRoot,
   PendingRoot = options.PendingRoot,
   ReceiptRoot = options.ReceiptRoot ?? (string.IsNullOrWhiteSpace(options.VaultRoot) ? null : Path.Combine(options.VaultRoot, "receipts")),
   IncludeHostPaths = options.IncludeHostPaths,
   Catalog = options.Catalog,
   TargetPathOverride = options.TargetPathOverride,
   TargetPathOverrides = options.TargetPathOverrides
  };

  public static PatchDryRunPlan PreviewDryRun(PatchTargetId targetId, string ruleId = null, PatchExecutionOptions options = null) {
   options ??= new PatchExecutionOptions();
   var scan = PatchScanner.ScanTarget(targetId, ToScanOptions(options));
   if (scan.State == PatchState.NotInstalled || string.IsNullOrWhiteSpace(scan.TargetPath) || string.IsNullOrWhiteSpace(scan.CurrentSha256)) {
    return new PatchDryRunPlan(
     false, targetId, ruleId, scan.TargetPath, scan.Version, scan.CurrentSha256, null, scan.FileSize, 0,
     false, false, ImmutableArray<PatchDiffHunk>.Empty, ImmutableArray<string>.Empty,
     scan.ReasonCode, scan.Message,
     scan.Architecture, scan.SignatureMatched, false, scan.SignatureState,
     scan.HasVaultBackup, scan.ExternalBackupState, scan.ExternalBackupPath
    );
   }

   var catalog = options.Catalog ?? PatchRuleCatalog.BuiltIn;
   PatchRule rule = !string.IsNullOrWhiteSpace(ruleId)
    ? catalog.Find(ruleId)
    : catalog.ForTarget(targetId).FirstOrDefault(r => scan.AvailableRules.Any(s => s.RuleId == r.Id && s.Compatible))
      ?? catalog.ForTarget(targetId).FirstOrDefault(r => r.Id == scan.ActiveRuleId)
      ?? catalog.ForTarget(targetId).FirstOrDefault();

   if (rule == null || rule.TargetId != targetId) {
    return new PatchDryRunPlan(
     false, targetId, ruleId, scan.TargetPath, scan.Version, scan.CurrentSha256, null, scan.FileSize, scan.FileSize,
     scan.RequiresElevation, false, ImmutableArray<PatchDiffHunk>.Empty, ImmutableArray<string>.Empty,
     PatcherCodes.NoVerifiedRuleForBuild, PatcherMessages.NoVerifiedRuleMessage,
     scan.Architecture, scan.SignatureMatched, false, scan.SignatureState,
     scan.HasVaultBackup, scan.ExternalBackupState, scan.ExternalBackupPath
    );
   }

   byte[] targetBytes;
   string actualSha;
   try {
    targetBytes = PatcherNativeIo.ReadAllBytesSafe(scan.TargetPath, out actualSha);
   } catch (Exception ex) {
    return new PatchDryRunPlan(
     false, targetId, rule.Id, scan.TargetPath, scan.Version, scan.CurrentSha256, null, scan.FileSize, scan.FileSize,
     scan.RequiresElevation, ex is PatcherException pe && pe.Code == PatcherCodes.TargetInUse,
     ImmutableArray<PatchDiffHunk>.Empty, ImmutableArray<string>.Empty,
     ex is PatcherException pe2 ? pe2.Code : PatcherCodes.ReadFailed, ex.Message,
     scan.Architecture, scan.SignatureMatched, false, scan.SignatureState,
     scan.HasVaultBackup, scan.ExternalBackupState, scan.ExternalBackupPath
    );
   }

   var eval = PatchRuleEvaluator.Evaluate(rule, targetBytes, scan.Version);
   bool inUse = false;
   bool needsElev = scan.RequiresElevation;
   try {
    var probe = PatcherNativeIo.ProbeWriteAccess(scan.TargetPath);
    var running = PatcherNativeIo.FindRunningProcessesUsingPath(scan.TargetPath, includeParentElectronApp: PatchTargetCatalog.Get(targetId).IsElectronJs, includeUpdater: true);
    inUse = probe.InUse || running.Count > 0;
    needsElev = probe.NeedsElevation || scan.RequiresElevation;
   } catch { }
   var cacheDirs = GetElectronCacheDirs(targetId, options, scan.TargetPath).ToImmutableArray();

   if (eval.IsAlreadyPatched) {
    return new PatchDryRunPlan(
     true, targetId, rule.Id, scan.TargetPath, scan.Version, actualSha, actualSha,
     targetBytes.LongLength, targetBytes.LongLength, needsElev, inUse, ImmutableArray<PatchDiffHunk>.Empty, cacheDirs,
     PatcherCodes.AlreadyPatched,
     L.T("Байты обхода региона уже применены в файле; изменений при применении не требуется."),
     eval.Architecture, true, true, scan.SignatureState,
     scan.HasVaultBackup, scan.ExternalBackupState, scan.ExternalBackupPath
    );
   }

   if (!eval.Compatible || eval.IsPartial) {
    return new PatchDryRunPlan(
     false, targetId, rule.Id, scan.TargetPath, scan.Version, actualSha, null, targetBytes.LongLength, targetBytes.LongLength,
     needsElev, inUse, ImmutableArray<PatchDiffHunk>.Empty, cacheDirs,
     eval.ReasonCode, eval.Note,
     eval.Architecture, eval.SignatureMatched, false, scan.SignatureState,
     scan.HasVaultBackup, scan.ExternalBackupState, scan.ExternalBackupPath
    );
   }

   string predictedSha = PatcherNativeIo.Sha256Hex(eval.PredictedBytes);
   long predictedLen = eval.PredictedBytes.LongLength;

   return new PatchDryRunPlan(
    true, targetId, rule.Id, scan.TargetPath, scan.Version, actualSha, predictedSha,
    targetBytes.LongLength, predictedLen, needsElev, inUse, eval.Hunks, cacheDirs,
    PatcherCodes.DryRunReady,
    L.F("Готово к патчу: {0} изменений; предсказуемый SHA-256 вычислен без записи на диск.", eval.Hunks.Length),
    eval.Architecture, true, false, scan.SignatureState,
    scan.HasVaultBackup, scan.ExternalBackupState, scan.ExternalBackupPath
   );
  }

  public static async Task<PatchOperationResult> ApplyAsync(
   PatchTargetId targetId,
   string ruleId,
   string expectedOrigSha256 = null,
   PatchExecutionOptions options = null,
   CancellationToken cancellationToken = default
  ) {
   options ??= new PatchExecutionOptions();
   cancellationToken.ThrowIfCancellationRequested();

   var (scan, effectiveVault, vaultNeedsElevation) = await Task.Run(() => {
    var sc = PatchScanner.ScanTarget(targetId, ToScanOptions(options));
    string ev = PatchJournal.ResolveEffectiveVaultRoot(options.VaultRoot, sc.TargetPath);
    bool vne = !Program.IsAdmin() && !PatchJournal.CanWriteVaultWithoutElevation(ev);
    return (sc, ev, vne);
   }, cancellationToken).ConfigureAwait(false);
   if (scan.State == PatchState.Patched && (string.IsNullOrWhiteSpace(ruleId) || string.Equals(scan.ActiveRuleId, ruleId, StringComparison.Ordinal))) {
    return new PatchOperationResult(
     true, targetId, PatchState.Patched, PatcherCodes.AlreadyPatched,
     L.T("Цель уже пропатчена (повторное применение не требуется)."),
     scan.TargetPath, scan.ActiveRuleId ?? ruleId, scan.CurrentSha256, scan.CurrentSha256,
     0, false, false, PatcherMessages.ServerLimitationNote
    );
   }

   if ((scan.RequiresElevation || vaultNeedsElevation) && !Program.IsAdmin()) {
    if (!options.AllowElevation || !string.IsNullOrWhiteSpace(options.FixtureRoot)) {
     return Fail(targetId, scan.State, PatcherCodes.ElevationRequired, L.T("Для изменения выбранной папки требуются права администратора."), scan.TargetPath, ruleId, scan.CurrentSha256);
    }
    var elevOpts = WithVaultRoot(options, effectiveVault);
    var elevRes = await ElevateAsync("patcher-apply", targetId, ruleId, expectedOrigSha256 ?? scan.CurrentSha256, options.GetTargetPathOverride(targetId) ?? scan.TargetPath, elevOpts, cancellationToken);
    if (elevRes.Success && !elevRes.CacheCleared && !string.IsNullOrWhiteSpace(elevRes.TargetPath)) {
     bool userCleared = ClearElectronCaches(targetId, options, elevRes.TargetPath, out string userCacheNote);
     if (userCleared || !string.IsNullOrEmpty(userCacheNote)) {
      elevRes = elevRes with { CacheCleared = userCleared, Message = elevRes.Message + (string.IsNullOrEmpty(userCacheNote) ? "" : " " + userCacheNote) };
     }
    }
    return elevRes;
   }

   return await Task.Run(() => Apply(targetId, ruleId, expectedOrigSha256, options), cancellationToken);
  }

  public static async Task<PatchOperationResult> RestoreAsync(
   PatchTargetId targetId,
   PatchExecutionOptions options = null,
   CancellationToken cancellationToken = default
  ) {
   options ??= new PatchExecutionOptions();
   cancellationToken.ThrowIfCancellationRequested();

   var (scan, effectiveVault, vaultNeedsElevation) = await Task.Run(() => {
    var sc = PatchScanner.ScanTarget(targetId, ToScanOptions(options));
    string ev = PatchJournal.ResolveEffectiveVaultRoot(options.VaultRoot, sc.TargetPath);
    bool vne = !Program.IsAdmin() && !PatchJournal.CanWriteVaultWithoutElevation(ev);
    return (sc, ev, vne);
   }, cancellationToken).ConfigureAwait(false);
   if (scan.State == PatchState.NotInstalled) {
    return Fail(targetId, PatchState.NotInstalled, PatcherCodes.NotInstalled,
     L.T("Приложение не найдено в разрешённых папках."), null, null, null);
   }
   if (scan.State == PatchState.StaleAfterUpdate && scan.ReasonCode == PatcherCodes.StaleAfterUpdate) {
    return Fail(targetId, PatchState.StaleAfterUpdate, PatcherCodes.StaleAfterUpdate,
     L.T("Целевой файл изменился после патча (например, при обновлении приложения). Откат отклонён."),
     scan.TargetPath, scan.ActiveRuleId, scan.CurrentSha256);
   }
   if ((scan.RequiresElevation || vaultNeedsElevation) && !Program.IsAdmin()) {
    if (!options.AllowElevation || !string.IsNullOrWhiteSpace(options.FixtureRoot)) {
     return Fail(targetId, scan.State, PatcherCodes.ElevationRequired, L.T("Для восстановления выбранной папки требуются права администратора."), scan.TargetPath, scan.ActiveRuleId, scan.CurrentSha256);
    }
    var elevOpts = WithVaultRoot(options, effectiveVault);
    var elevRes = await ElevateAsync("patcher-restore", targetId, null, null, options.GetTargetPathOverride(targetId) ?? scan.TargetPath, elevOpts, cancellationToken);
    if (elevRes.Success && !elevRes.CacheCleared && !string.IsNullOrWhiteSpace(elevRes.TargetPath)) {
     bool userCleared = ClearElectronCaches(targetId, options, elevRes.TargetPath, out string userCacheNote);
     if (userCleared || !string.IsNullOrEmpty(userCacheNote)) {
      elevRes = elevRes with { CacheCleared = userCleared, Message = elevRes.Message + (string.IsNullOrEmpty(userCacheNote) ? "" : " " + userCacheNote) };
     }
    }
    return elevRes;
   }

   return await Task.Run(() => Restore(targetId, options), cancellationToken);
  }

  public static PatchOperationResult Apply(
   PatchTargetId targetId,
   string ruleId,
   string expectedOrigSha256 = null,
   PatchExecutionOptions options = null
  ) {
   options ??= new PatchExecutionOptions();
   var scanOpts = ToScanOptions(options);
   var discovered = PatchScanner.DiscoverTarget(targetId, scanOpts);
   if (discovered.ReparseErrorPath != null) {
    return Fail(targetId, PatchState.IncompatibleVersion, PatcherCodes.SymlinkOrReparseRejected, L.F("Отклонён небезопасный путь (reparse point): {0}", discovered.ReparseErrorPath), null, ruleId, null);
   }
   if (discovered.Path == null) {
    return Fail(targetId, PatchState.NotInstalled, PatcherCodes.NotInstalled, L.T("Приложение не найдено в разрешённых папках."), null, ruleId, null);
   }

   string effectiveVault = PatchJournal.ResolveEffectiveVaultRoot(options.VaultRoot, discovered.Path);
   var journal = new PatchJournal(effectiveVault);
   string receiptRoot = options.ReceiptRoot ?? journal.ReceiptsDirectory;

   var latch = PatcherPendingLatch.InspectWithReceipt(options.PendingRoot, receiptRoot, options.AdmittedReceipt, targetId: targetId);
   if (latch == PatcherPendingLatch.LatchState.Busy) {
    return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PendingOperationInProgress, L.T("Другая операция патчера ещё выполняется."), null, ruleId, null);
   }
   if (latch == PatcherPendingLatch.LatchState.Unresolved) {
    return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PendingOperationUnresolved, L.T("Предыдущая операция патчера завершилась без подтверждения; сначала выполните восстановление."), null, ruleId, null);
   }

   var catalog = options.Catalog ?? PatchRuleCatalog.BuiltIn;
   var rule = catalog.Find(ruleId);
   if (rule == null || rule.TargetId != targetId) {
    return Fail(targetId, PatchState.IncompatibleVersion, PatcherCodes.NoVerifiedRuleForBuild, PatcherMessages.NoVerifiedRuleMessage, discovered.Path, ruleId, null);
   }

   IDisposable lockHandle;
   try {
    lockHandle = journal.AcquireLock(options.LockTimeout);
   } catch (PatcherException ex) {
    return Fail(targetId, PatchState.Unpatched, ex.Code, ex.Message, discovered.Path, rule.Id, null);
   } catch (UnauthorizedAccessException) {
    return Fail(targetId, PatchState.Unpatched, PatcherCodes.ElevationRequired, L.T("Недостаточно прав для доступа к хранилищу патчера; требуется подтверждение UAC."), discovered.Path, rule.Id, null);
   }

   using (lockHandle) {
    byte[] origBytes;
    string origSha;
    try {
     origBytes = PatcherNativeIo.ReadAllBytesSafe(discovered.Path, out origSha);
    } catch (Exception ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex is PatcherException pe ? pe.Code : PatcherCodes.ReadFailed, ex.Message, discovered.Path, rule.Id, null);
    }

    if (!string.IsNullOrWhiteSpace(expectedOrigSha256) &&
        !string.Equals(origSha, expectedOrigSha256.Trim(), StringComparison.OrdinalIgnoreCase)) {
     return Fail(targetId, PatchState.StaleAfterUpdate, PatcherCodes.TargetChangedSinceScan,
      L.T("Файл изменился с момента сканирования; повторите анализ."), discovered.Path, rule.Id, origSha);
    }

    PatchJournalSnapshot snapshot;
    try {
     snapshot = journal.ReadSnapshotReadOnly();
    } catch (PatcherException ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, discovered.Path, rule.Id, origSha);
    }

    var existingEntry = snapshot.Document.Entries.FirstOrDefault(e => string.Equals(e.TargetPath, Path.GetFullPath(discovered.Path), StringComparison.OrdinalIgnoreCase));
    if (existingEntry != null && existingEntry.Phase == "Patched" && string.Equals(origSha, existingEntry.PatchedHash, StringComparison.OrdinalIgnoreCase)) {
     return new PatchOperationResult(
      true, targetId, PatchState.Patched, PatcherCodes.AlreadyPatched,
      L.T("Цель уже пропатчена; файл и резервная копия не изменялись."),
      discovered.Path, existingEntry.RuleId ?? rule.Id, origSha, origSha,
      snapshot.Generation, false, Program.IsAdmin(), PatcherMessages.ServerLimitationNote
     );
    }

    if (existingEntry != null && (existingEntry.Phase == "Applying" || existingEntry.Phase == "Restoring" || existingEntry.Phase == "Failed")) {
     return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PendingOperationUnresolved,
      L.T("Обнаружена незавершённая транзакция в журнале; сначала выполните восстановление."), discovered.Path, rule.Id, origSha);
    }

    var eval = PatchRuleEvaluator.Evaluate(rule, origBytes, discovered.Version);
    if (eval.IsAlreadyPatched) {
     return Fail(targetId, PatchState.ExternalPatch, PatcherCodes.ExternalPatchDetected,
      L.T("Обнаружена внешняя модификация вне хранилища AGDNS; применение и откат без резервной копии невозможны."),
      discovered.Path, rule.Id, origSha, snapshot.Generation);
    }
    if (!eval.Compatible || eval.IsPartial || eval.PredictedBytes == null) {
     return Fail(targetId, eval.IsPartial ? PatchState.StaleAfterUpdate : PatchState.IncompatibleVersion, eval.ReasonCode, eval.Note, discovered.Path, rule.Id, origSha);
    }

    if (rule.Kind == PatchKind.BinaryFixedLength && eval.PredictedBytes.LongLength != origBytes.LongLength) {
     return Fail(targetId, PatchState.IncompatibleVersion, PatcherCodes.InvalidRule, L.T("Нарушена инвариантность длины бинарного патча."), discovered.Path, rule.Id, origSha);
    }

    // Check running processes, file-in-use, and ACL requirements BEFORE creating vault backup or mutating journal.
    try {
     var running = PatcherNativeIo.FindRunningProcessesUsingPath(discovered.Path, includeParentElectronApp: PatchTargetCatalog.Get(targetId).IsElectronJs, includeUpdater: true);
     if (running.Count > 0) {
      return Fail(targetId, PatchState.Unpatched, PatcherCodes.TargetInUse,
       L.F("Приложение запущено или обновляется ({0}). Закройте его и повторите.", string.Join(", ", running.Select(r => r.Name + " (PID " + r.Pid + ")"))), discovered.Path, rule.Id, origSha);
     }
     var probe = PatcherNativeIo.ProbeWriteAccess(discovered.Path);
     if (probe.InUse) {
      return Fail(targetId, PatchState.Unpatched, PatcherCodes.TargetInUse,
       L.T("Целевой файл используется запущенным процессом. Закройте приложение и повторите."), discovered.Path, rule.Id, origSha);
     }
     if (probe.NeedsElevation) {
      return Fail(targetId, PatchState.Unpatched, PatcherCodes.ElevationRequired,
       L.T("Недостаточно прав для записи в папку приложения; требуется подтверждение UAC."), discovered.Path, rule.Id, origSha);
     }
    } catch (PatcherException ex) {
     return Fail(targetId, PatchState.Unpatched, ex.Code, ex.Message, discovered.Path, rule.Id, origSha);
    } catch (UnauthorizedAccessException) {
     return Fail(targetId, PatchState.Unpatched, PatcherCodes.ElevationRequired,
      L.T("Недостаточно прав для записи в папку приложения; требуется подтверждение UAC."), discovered.Path, rule.Id, origSha);
    }

    string predictedSha = PatcherNativeIo.Sha256Hex(eval.PredictedBytes);
    string nowUtc = DateTimeOffset.UtcNow.ToString("O");

    // 1. Store verified original backup inside vault (never .bak next to target).
    try {
     journal.StoreBackup(origBytes, origSha);
    } catch (PatcherException ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, discovered.Path, rule.Id, origSha);
    }

    // 2. Journal "Applying" via CAS before touching target.
    var applyingEntry = new PatchJournalEntry {
     TargetId = targetId,
     TargetPath = Path.GetFullPath(discovered.Path),
     Phase = "Applying",
     RuleId = rule.Id,
     Version = discovered.Version,
     OrigHash = origSha,
     PatchedHash = predictedSha,
     OrigSize = origBytes.LongLength,
     PatchedSize = eval.PredictedBytes.LongLength,
     CreatedUtc = existingEntry?.CreatedUtc ?? nowUtc,
     UpdatedUtc = nowUtc,
     LastErrorCode = null
    };

    try {
     snapshot = journal.CommitCas(snapshot, doc => PatchJournal.UpsertEntry(doc, applyingEntry));
    } catch (PatcherException ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, discovered.Path, rule.Id, origSha);
    }

    // 3. Optional test fault hook before atomic replace.
    try {
     options.BeforeAtomicReplaceTestHook?.Invoke(journal, applyingEntry);
    } catch (Exception ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PostWriteVerifyFailed, ex.Message, discovered.Path, rule.Id, origSha, snapshot.Generation);
    }

    // 4. Atomic write in target dir -> Flush(true) -> temp SHA-256 verify -> File.Replace.
    try {
     PatcherNativeIo.AtomicWriteNewOrReplace(discovered.Path, eval.PredictedBytes, predictedSha, options.BeforeReplaceTestHook);
    } catch (PatcherException ex) when (ex.Code == PatcherCodes.TargetInUse || ex.Code == PatcherCodes.PostWriteVerifyFailed || ex.Code == PatcherCodes.InsufficientSpace) {
     // Target was not replaced; roll back Applying phase cleanly if disk file is unchanged.
     bool unchanged = false;
     try { PatcherNativeIo.ReadAllBytesSafe(discovered.Path, out string diskSha); unchanged = string.Equals(diskSha, origSha, StringComparison.OrdinalIgnoreCase); } catch { }
     if (unchanged) {
      try {
       snapshot = journal.CommitCas(snapshot, doc => {
        doc.Entries.RemoveAll(e => string.Equals(e.TargetPath, applyingEntry.TargetPath, StringComparison.OrdinalIgnoreCase));
       });
      } catch { }
      return Fail(targetId, PatchState.Unpatched, ex.Code, ex.Message, discovered.Path, rule.Id, origSha, snapshot.Generation);
     }
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, discovered.Path, rule.Id, origSha, snapshot.Generation);
    } catch (UnauthorizedAccessException) {
     bool unchanged = false;
     try { PatcherNativeIo.ReadAllBytesSafe(discovered.Path, out string diskSha); unchanged = string.Equals(diskSha, origSha, StringComparison.OrdinalIgnoreCase); } catch { }
     if (unchanged) {
      try {
       snapshot = journal.CommitCas(snapshot, doc => {
        doc.Entries.RemoveAll(e => string.Equals(e.TargetPath, applyingEntry.TargetPath, StringComparison.OrdinalIgnoreCase));
       });
      } catch { }
      return Fail(targetId, PatchState.Unpatched, PatcherCodes.ElevationRequired, L.T("Нет прав записи; требуется UAC."), discovered.Path, rule.Id, origSha, snapshot.Generation);
     }
     return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.ElevationRequired, L.T("Нет прав записи после начала изменения файла; используйте восстановление."), discovered.Path, rule.Id, origSha, snapshot.Generation);
    } catch (Exception ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PostWriteVerifyFailed, ex.Message, discovered.Path, rule.Id, origSha, snapshot.Generation);
    }

    // 5. Post-write re-scan and hash verification.
    try {
     byte[] actualBytes = PatcherNativeIo.ReadAllBytesSafe(discovered.Path, out string actualSha);
     var postEval = PatchRuleEvaluator.Evaluate(rule, actualBytes, discovered.Version);
     if (!string.Equals(actualSha, predictedSha, StringComparison.OrdinalIgnoreCase) || !postEval.IsAlreadyPatched) {
      // Attempt immediate verified rollback from vault backup.
      bool rolledBack = TryEmergencyRollback(discovered.Path, origSha, journal, snapshot);
      return Fail(targetId, rolledBack ? PatchState.Unpatched : PatchState.RecoveryNeeded, PatcherCodes.PostWriteVerifyFailed,
       L.T("Проверка файла после записи не пройдена."), discovered.Path, rule.Id, origSha, snapshot.Generation);
     }
    } catch (Exception ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PostWriteVerifyFailed, ex.Message, discovered.Path, rule.Id, origSha, snapshot.Generation);
    }

    // 6. Electron compile-cache cleanup on JS targets.
    bool cacheCleared = ClearElectronCaches(targetId, options, discovered.Path, out string cacheNote);

    // 7. Commit terminal "Patched" receipt via CAS.
    var patchedEntry = PatchJournal.CloneEntry(applyingEntry);
    patchedEntry.Phase = "Patched";
    patchedEntry.UpdatedUtc = DateTimeOffset.UtcNow.ToString("O");
    patchedEntry.LastErrorCode = null;
    try {
     snapshot = journal.CommitCas(snapshot, doc => PatchJournal.UpsertEntry(doc, patchedEntry));
    } catch (PatcherException ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, discovered.Path, rule.Id, origSha, snapshot.Generation);
    }

    return new PatchOperationResult(
     true, targetId, PatchState.Patched, PatcherCodes.Applied,
     L.T("Патч успешно применён и подтверждён проверкой SHA-256.") + (string.IsNullOrEmpty(cacheNote) ? "" : " " + cacheNote),
     discovered.Path, rule.Id, origSha, predictedSha, snapshot.Generation,
     cacheCleared, Program.IsAdmin(), PatcherMessages.ServerLimitationNote
    );
   }
  }

  public static PatchOperationResult Restore(PatchTargetId targetId, PatchExecutionOptions options = null) {
   options ??= new PatchExecutionOptions();
   var scanOpts = ToScanOptions(options);
   var discovered = PatchScanner.DiscoverTarget(targetId, scanOpts);

   if (discovered.ReparseErrorPath != null) {
    return Fail(targetId, PatchState.IncompatibleVersion, PatcherCodes.SymlinkOrReparseRejected,
     L.F("Отклонён небезопасный путь (reparse point): {0}", discovered.ReparseErrorPath), null, null, null);
   }
   if (discovered.Path == null) {
    return Fail(targetId, PatchState.NotInstalled, PatcherCodes.NotInstalled,
     L.T("Приложение не найдено в разрешённых папках."), null, null, null);
   }

   string effectiveVault = PatchJournal.ResolveEffectiveVaultRoot(options.VaultRoot, discovered.Path);
   var journal = new PatchJournal(effectiveVault);

   IDisposable lockHandle;
   try {
    lockHandle = journal.AcquireLock(options.LockTimeout);
   } catch (PatcherException ex) {
    return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, discovered.Path, null, null);
   } catch (UnauthorizedAccessException) {
    return Fail(targetId, PatchState.Unpatched, PatcherCodes.ElevationRequired, L.T("Недостаточно прав для доступа к хранилищу патчера; требуется подтверждение UAC."), discovered.Path, null, null);
   }

   using (lockHandle) {
    PatchJournalSnapshot snapshot;
    try {
     snapshot = journal.ReadSnapshotReadOnly();
    } catch (PatcherException ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, discovered.Path, null, null);
    }

    string canonicalPath = Path.GetFullPath(discovered.Path);
    var entry = snapshot.Document.Entries.FirstOrDefault(e => string.Equals(e.TargetPath, canonicalPath, StringComparison.OrdinalIgnoreCase));

    byte[] currentBytes;
    string currentSha;
    try {
     currentBytes = PatcherNativeIo.ReadAllBytesSafe(canonicalPath, out currentSha);
    } catch (Exception ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex is PatcherException pe ? pe.Code : PatcherCodes.ReadFailed, ex.Message, canonicalPath, entry?.RuleId, null);
    }

    if (entry == null || string.IsNullOrWhiteSpace(entry.OrigHash) ||
        (entry.Phase != "Patched" && entry.Phase != "Applying" && entry.Phase != "Restoring" && entry.Phase != "Failed")) {
     // Check if a cryptographically verified external backup (.agybak / .bak / .ag_backup) exists for an externally patched target.
     var catalog = options.Catalog ?? PatchRuleCatalog.BuiltIn;
     var evals = catalog.ForTarget(targetId).Select(r => PatchRuleEvaluator.EvaluateBytesOnly(r, currentBytes)).ToList();
     bool isExtPatched = evals.Any(ev => ev.IsAlreadyPatched);
     if (isExtPatched) {
      var (extState, extPath, extBytes) = PatchScanner.InspectExternalBackup(targetId, canonicalPath, currentSha, PatchState.ExternalPatch, catalog);
      if (extState != PatchExternalBackupState.VerifiedOriginal || extBytes == null) {
       var vm = PatchScanner.FindVaultOriginal(journal, catalog, targetId, currentBytes.LongLength, currentSha, loadBytes: true);
       if (vm.Bytes != null) { extState = PatchExternalBackupState.VerifiedOriginal; extPath = vm.Path; extBytes = vm.Bytes; }
      }
      if (extState == PatchExternalBackupState.VerifiedOriginal && extBytes != null) {
       string extOrigSha = PatcherNativeIo.Sha256Hex(extBytes);
       try {
        var runningExt = PatcherNativeIo.FindRunningProcessesUsingPath(canonicalPath, includeParentElectronApp: PatchTargetCatalog.Get(targetId).IsElectronJs, includeUpdater: true);
        if (runningExt.Count > 0) {
         return Fail(targetId, PatchState.ExternalPatch, PatcherCodes.TargetInUse,
          L.F("Приложение запущено или обновляется ({0}). Закройте его и повторите восстановление.", string.Join(", ", runningExt.Select(r => r.Name + " (PID " + r.Pid + ")"))), canonicalPath, null, currentSha, snapshot.Generation);
        }
        var probeExt = PatcherNativeIo.ProbeWriteAccess(canonicalPath);
        if (probeExt.InUse) {
         return Fail(targetId, PatchState.ExternalPatch, PatcherCodes.TargetInUse,
          L.T("Целевой файл используется запущенным процессом. Закройте приложение и повторите восстановление."), canonicalPath, null, currentSha, snapshot.Generation);
        }
        if (probeExt.NeedsElevation) {
         return Fail(targetId, PatchState.ExternalPatch, PatcherCodes.ElevationRequired,
          L.T("Для восстановления требуются права администратора (UAC)."), canonicalPath, null, currentSha, snapshot.Generation);
        }
       } catch (PatcherException ex) {
        return Fail(targetId, PatchState.ExternalPatch, ex.Code, ex.Message, canonicalPath, null, currentSha, snapshot.Generation);
       }
       try {
        PatcherNativeIo.AtomicWriteNewOrReplace(canonicalPath, extBytes, extOrigSha, options.BeforeReplaceTestHook);
        PatcherNativeIo.ReadAllBytesSafe(canonicalPath, out string restoredExtSha);
        if (!string.Equals(restoredExtSha, extOrigSha, StringComparison.OrdinalIgnoreCase)) {
         return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PostWriteVerifyFailed,
          L.T("Хеш восстановленного файла не совпал с резервной копией."), canonicalPath, null, currentSha, snapshot.Generation);
        }
       } catch (PatcherException ex) {
        return Fail(targetId, PatchState.ExternalPatch, ex.Code, ex.Message, canonicalPath, null, currentSha, snapshot.Generation);
       } catch (UnauthorizedAccessException) {
        return Fail(targetId, PatchState.ExternalPatch, PatcherCodes.ElevationRequired,
         L.T("Недостаточно прав для восстановления файла."), canonicalPath, null, currentSha, snapshot.Generation);
       }
       bool extCacheCleared = ClearElectronCaches(targetId, options, canonicalPath, out string extCacheNote);
       PatcherPendingLatch.ClearForTarget(targetId, options.PendingRoot);

    return new PatchOperationResult(
        true, targetId, PatchState.Unpatched, PatcherCodes.Restored,
        L.F("Исходный файл восстановлен из проверенной внешней резервной копии ({0}).", Path.GetFileName(extPath)) + (string.IsNullOrEmpty(extCacheNote) ? "" : " " + extCacheNote),
        canonicalPath, null, currentSha, extOrigSha, snapshot.Generation,
        extCacheCleared, Program.IsAdmin(), PatcherMessages.ServerLimitationNote
       );
      }
     }
     return Fail(targetId, isExtPatched ? PatchState.ExternalPatch : PatchState.Unpatched, PatcherCodes.NoBackupAvailable,
      L.T("В хранилище нет резервной копии для восстановления."), canonicalPath, null, currentSha);
    }

    // Hash-gated restore: if target was marked Patched and changed externally (e.g. app auto-update), refuse STALE_AFTER_UPDATE!
    if (entry.Phase == "Patched" &&
        !string.Equals(currentSha, entry.PatchedHash, StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(currentSha, entry.OrigHash, StringComparison.OrdinalIgnoreCase)) {
     return Fail(targetId, PatchState.StaleAfterUpdate, PatcherCodes.StaleAfterUpdate,
      L.T("Целевой файл изменился после патча (например, при обновлении приложения). Откат отклонён."), canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
    }

    byte[] backupBytes;
    try {
     backupBytes = journal.ReadVerifiedBackup(entry.OrigHash);
    } catch (PatcherException ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
    }

    // If current file already matches original verified backup, finalize cleanly as Restored.
    if (string.Equals(currentSha, entry.OrigHash, StringComparison.OrdinalIgnoreCase)) {
     var alreadyRestored = PatchJournal.CloneEntry(entry);
     alreadyRestored.Phase = "Restored";
     alreadyRestored.UpdatedUtc = DateTimeOffset.UtcNow.ToString("O");
     alreadyRestored.LastErrorCode = null;
     try {
      snapshot = journal.CommitCas(snapshot, doc => PatchJournal.UpsertEntry(doc, alreadyRestored));
     } catch (PatcherException ex) {
      return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
     }
     PatcherPendingLatch.ClearForTarget(targetId, options.PendingRoot);

    return new PatchOperationResult(
      true, targetId, PatchState.Unpatched, PatcherCodes.Restored,
      L.T("Исходный файл уже восстановлен."), canonicalPath, entry.RuleId, currentSha, entry.OrigHash,
      snapshot.Generation, false, Program.IsAdmin(), PatcherMessages.ServerLimitationNote
     );
    }

    // Probe running processes, file lock, and ACL before modifying journal.
    PatchState preRestoreState = entry.Phase == "Patched" ? PatchState.Patched : PatchState.RecoveryNeeded;
    try {
     var running = PatcherNativeIo.FindRunningProcessesUsingPath(canonicalPath, includeParentElectronApp: PatchTargetCatalog.Get(targetId).IsElectronJs, includeUpdater: true);
     if (running.Count > 0) {
      return Fail(targetId, preRestoreState, PatcherCodes.TargetInUse,
       L.F("Приложение запущено или обновляется ({0}). Закройте его и повторите восстановление.", string.Join(", ", running.Select(r => r.Name + " (PID " + r.Pid + ")"))), canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
     }
     var probe = PatcherNativeIo.ProbeWriteAccess(canonicalPath);
     if (probe.InUse) {
      return Fail(targetId, preRestoreState, PatcherCodes.TargetInUse,
       L.T("Целевой файл используется запущенным процессом. Закройте приложение и повторите восстановление."), canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
     }
     if (probe.NeedsElevation) {
      return Fail(targetId, preRestoreState, PatcherCodes.ElevationRequired,
       L.T("Для восстановления требуются права администратора (UAC)."), canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
     }
    } catch (PatcherException ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
    }

    var restoringEntry = PatchJournal.CloneEntry(entry);
    restoringEntry.Phase = "Restoring";
    restoringEntry.UpdatedUtc = DateTimeOffset.UtcNow.ToString("O");
    try {
     snapshot = journal.CommitCas(snapshot, doc => PatchJournal.UpsertEntry(doc, restoringEntry));
    } catch (PatcherException ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
    }

    try {
     PatcherNativeIo.AtomicWriteNewOrReplace(canonicalPath, backupBytes, entry.OrigHash, options.BeforeReplaceTestHook);
     PatcherNativeIo.ReadAllBytesSafe(canonicalPath, out string restoredSha);
     if (!string.Equals(restoredSha, entry.OrigHash, StringComparison.OrdinalIgnoreCase)) {
      return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PostWriteVerifyFailed,
       L.T("Хеш восстановленного файла не совпал с исходной копией."), canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
     }
    } catch (PatcherException ex) {
     bool unchanged = false;
     try { PatcherNativeIo.ReadAllBytesSafe(canonicalPath, out string diskSha); unchanged = string.Equals(diskSha, currentSha, StringComparison.OrdinalIgnoreCase); } catch { }
     if (unchanged && entry.Phase == "Patched") {
      try { snapshot = journal.CommitCas(snapshot, doc => PatchJournal.UpsertEntry(doc, entry)); } catch { }
      return Fail(targetId, PatchState.Patched, ex.Code, ex.Message, canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
     }
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
    } catch (UnauthorizedAccessException) {
     bool unchanged = false;
     try { PatcherNativeIo.ReadAllBytesSafe(canonicalPath, out string diskSha); unchanged = string.Equals(diskSha, currentSha, StringComparison.OrdinalIgnoreCase); } catch { }
     if (unchanged && entry.Phase == "Patched") {
      try { snapshot = journal.CommitCas(snapshot, doc => PatchJournal.UpsertEntry(doc, entry)); } catch { }
      return Fail(targetId, PatchState.Patched, PatcherCodes.ElevationRequired, L.T("Недостаточно прав для восстановления файла."), canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
     }
     return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.ElevationRequired,
      L.T("Недостаточно прав для восстановления файла."), canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
    }

    bool cacheCleared = ClearElectronCaches(targetId, options, canonicalPath, out string cacheNote);

    var restoredEntry = PatchJournal.CloneEntry(restoringEntry);
    restoredEntry.Phase = "Restored";
    restoredEntry.UpdatedUtc = DateTimeOffset.UtcNow.ToString("O");
    restoredEntry.LastErrorCode = null;
    try {
     snapshot = journal.CommitCas(snapshot, doc => PatchJournal.UpsertEntry(doc, restoredEntry));
    } catch (PatcherException ex) {
     return Fail(targetId, PatchState.RecoveryNeeded, ex.Code, ex.Message, canonicalPath, entry.RuleId, currentSha, snapshot.Generation);
    }

    PatcherPendingLatch.ClearForTarget(targetId, options.PendingRoot);

    return new PatchOperationResult(
     true, targetId, PatchState.Unpatched, PatcherCodes.Restored,
     L.T("Исходный файл восстановлен из проверенной резервной копии.") + (string.IsNullOrEmpty(cacheNote) ? "" : " " + cacheNote),
     canonicalPath, entry.RuleId, currentSha, entry.OrigHash, snapshot.Generation,
     cacheCleared, Program.IsAdmin(), PatcherMessages.ServerLimitationNote
    );
   }
  }

  static bool TryEmergencyRollback(string targetPath, string origHash, PatchJournal journal, PatchJournalSnapshot snapshot) {
   try {
    byte[] orig = journal.ReadVerifiedBackup(origHash);
    PatcherNativeIo.AtomicWriteNewOrReplace(targetPath, orig, origHash);
    PatcherNativeIo.ReadAllBytesSafe(targetPath, out string rolledSha);
    if (!string.Equals(rolledSha, origHash, StringComparison.OrdinalIgnoreCase)) throw new IOException("Emergency rollback hash mismatch.");
    journal.CommitCas(snapshot, doc => {
     var e = doc.Entries.FirstOrDefault(x => string.Equals(x.TargetPath, Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase));
     if (e != null) { e.Phase = "Restored"; e.LastErrorCode = PatcherCodes.PostWriteVerifyFailed; e.UpdatedUtc = DateTimeOffset.UtcNow.ToString("O"); }
    });
    return true;
   } catch {
    try {
     journal.CommitCas(snapshot, doc => {
      var e = doc.Entries.FirstOrDefault(x => string.Equals(x.TargetPath, Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase));
      if (e != null) { e.Phase = "Failed"; e.LastErrorCode = PatcherCodes.PostWriteVerifyFailed; e.UpdatedUtc = DateTimeOffset.UtcNow.ToString("O"); }
     });
    } catch { }
    return false;
   }
  }

  static async Task<PatchOperationResult> ElevateAsync(
   string action,
   PatchTargetId targetId,
   string ruleId,
   string expectedHash,
   string targetPath,
   PatchExecutionOptions options,
   CancellationToken cancellationToken
  ) {
   string elevatedVaultArg = options.VaultRoot;
   string elevatedPendingArg = options.PendingRoot;
#if !TESTS
   // Release elevated worker forbids --patcher-vault / --patcher-pending-root overrides (TEST_STAND_NOT_IN_RELEASE)
   // and always uses the canonical protected ProgramData vault & pending latch paths.
   elevatedVaultArg = null;
   elevatedPendingArg = null;
#endif
   var journal = new PatchJournal(elevatedVaultArg);
   string receiptRoot = options.ReceiptRoot ?? journal.ReceiptsDirectory;
   var prior = PatcherPendingLatch.Inspect(elevatedPendingArg, receiptRoot, targetId: targetId);
   if (prior == PatcherPendingLatch.LatchState.Busy) {
    return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PendingOperationInProgress, L.T("Другая операция патчера ещё выполняется."), null, ruleId, null);
   }
   if (prior == PatcherPendingLatch.LatchState.Unresolved && action != "patcher-restore") {
    return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PendingOperationUnresolved, L.T("Предыдущая операция патчера не подтверждена."), null, ruleId, null);
   }

   string id = Guid.NewGuid().ToString("N");
   var notAfter = DateTimeOffset.UtcNow.Add(ElevationDeadline);
   try {
    PatcherPendingLatch.Mark(id, action, notAfter, elevatedPendingArg, targetId: targetId);
   } catch (Exception ex) {
    return Fail(targetId, PatchState.Unpatched, PatcherCodes.PendingOperationUnresolved, ex.Message, null, ruleId, null);
   }

   string args = BuildElevatedArgs(action, targetId, ruleId, expectedHash, targetPath, id, notAfter, elevatedVaultArg, elevatedPendingArg);
   var psi = new ProcessStartInfo(Environment.ProcessPath) {
    UseShellExecute = true,
    Verb = Program.ElevationVerb,
    WindowStyle = ProcessWindowStyle.Hidden,
    Arguments = args
   };

   try {
    cancellationToken.ThrowIfCancellationRequested();
    using var proc = await Task.Run(() => Process.Start(psi));
    if (proc == null) {
     PatcherPendingLatch.Clear(id, elevatedPendingArg);
     return Fail(targetId, PatchState.Unpatched, PatcherCodes.ElevationStartFailed, L.T("Не удалось запустить процесс с правами администратора."), null, ruleId, null);
    }
    using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    cts.CancelAfter(ElevationDeadline);
    try {
     await proc.WaitForExitAsync(cts.Token);
    } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
     throw;
    } catch (OperationCanceledException) {
     return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.ElevationTimeout, L.T("Истекло время ожидания операции патчера."), null, ruleId, null);
    }

    string receiptPath = PatcherPendingLatch.ReceiptPath(receiptRoot, id);
    if (File.Exists(receiptPath)) {
     try {
      string json = File.ReadAllText(receiptPath);
      using var doc = JsonDocument.Parse(json);
      if (PatcherPendingLatch.IsTerminalReceipt(doc.RootElement, id, action) &&
          doc.RootElement.TryGetProperty("Result", out var resEl)) {
       var res = JsonSerializer.Deserialize<PatchOperationResult>(resEl.GetRawText(), PatcherJson.Options);
       PatcherPendingLatch.Clear(id, elevatedPendingArg);
       if (res != null) return res;
      }
     } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) {
      return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PendingOperationUnresolved, L.T("Не удалось прочитать подтверждающий чек операции патчера: ") + ex.Message, null, ruleId, null);
     }
    }
    return Fail(targetId, PatchState.RecoveryNeeded, PatcherCodes.PendingOperationUnresolved, L.T("Не найден подтверждающий чек операции патчера."), null, ruleId, null);
   } catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) {
    PatcherPendingLatch.Clear(id, elevatedPendingArg);
    return Fail(targetId, PatchState.Unpatched, PatcherCodes.ElevationCancelled, L.T("Запрос прав администратора (UAC) отменён пользователем."), null, ruleId, null);
   } catch (Win32Exception ex) {
    PatcherPendingLatch.Clear(id, elevatedPendingArg);
    return Fail(targetId, PatchState.Unpatched, PatcherCodes.ElevationStartFailed, L.T("Не удалось запустить процесс с правами администратора: ") + ex.Message, null, ruleId, null);
   }
  }

  internal static string BuildElevatedArgs(
   string action,
   PatchTargetId targetId,
   string ruleId,
   string expectedHash,
   string targetPath,
   string operationId,
   DateTimeOffset notAfter,
   string vaultRoot,
   string pendingRoot
  ) {
   string cliCmd = action == "patcher-apply" ? "--patcher-elevated-apply"
    : action == "patcher-restore" ? "--patcher-elevated-restore"
    : throw new ArgumentException("Unsupported elevated patcher action: " + action, nameof(action));
   var parts = new List<string> {
    cliCmd,
    targetId.ToString(),
    "--operation-id", operationId,
    "--not-after-ms", notAfter.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)
   };
   if (!string.IsNullOrWhiteSpace(ruleId)) {
    parts.Add("--rule");
    parts.Add(QuoteArg(ruleId));
   }
   if (!string.IsNullOrWhiteSpace(expectedHash)) {
    parts.Add("--expected-hash");
    parts.Add(expectedHash);
   }
   if (!string.IsNullOrWhiteSpace(targetPath)) {
    parts.Add("--target-path");
    parts.Add(QuoteArg(targetPath));
   }
   if (!string.IsNullOrWhiteSpace(vaultRoot)) {
    parts.Add("--patcher-vault");
    parts.Add(QuoteArg(vaultRoot));
   }
   if (!string.IsNullOrWhiteSpace(pendingRoot)) {
    parts.Add("--patcher-pending-root");
    parts.Add(QuoteArg(pendingRoot));
   }
   return string.Join(" ", parts);
  }

  static string QuoteArg(string s) {
   if (s.Contains('"') || s.Any(char.IsControl)) throw new ArgumentException("Invalid argument token.");
   return Program.QuoteWin32Arg(s, alwaysQuote: false);
  }

  internal static IEnumerable<string> GetElectronCacheDirs(PatchTargetId targetId, PatchExecutionOptions options, string targetPath = null) {
   if (!PatchTargetCatalog.Get(targetId).IsElectronJs) yield break;
   if (targetId == PatchTargetId.Cline) yield break;   // a JSON settings file: no editor code cache to clear

   var roots = new List<string>();
   if (options.CacheRootsOverride != null) {
    roots.AddRange(options.CacheRootsOverride.Where(r => !string.IsNullOrWhiteSpace(r)));
   } else {
    string targetUserProfile = ExtractUserProfileFromPath(targetPath);
    if (!string.IsNullOrWhiteSpace(targetUserProfile)) {
     roots.Add(Path.Combine(targetUserProfile, "AppData", "Roaming", "Antigravity IDE"));
     roots.Add(Path.Combine(targetUserProfile, "AppData", "Roaming", "Antigravity"));
     roots.Add(Path.Combine(targetUserProfile, "scoop", "persist", "antigravity-ide", "data", "user-data"));
    }
    // Portable Electron installs store user-data alongside the install root (e.g. <root>\data\user-data).
    if (!string.IsNullOrWhiteSpace(targetPath)) {
     try {
      string p = Path.GetDirectoryName(Path.GetFullPath(targetPath));
      for (int depth = 0; depth < 4 && !string.IsNullOrEmpty(p); depth++) {
       string portableData = Path.Combine(p, "data", "user-data");
       if (Directory.Exists(portableData)) roots.Add(portableData);
       p = Path.GetDirectoryName(p);
      }
     } catch { }
    }
    string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    if (!string.IsNullOrWhiteSpace(appData)) {
     roots.Add(Path.Combine(appData, "Antigravity IDE"));
     roots.Add(Path.Combine(appData, "Antigravity"));
    }
    if (!string.IsNullOrWhiteSpace(userProfile)) roots.Add(Path.Combine(userProfile, "scoop", "persist", "antigravity-ide", "data", "user-data"));
   }

   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach (string root in roots) {
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
    foreach (string sub in new[] { "CachedData", Path.Combine("Code Cache", "js") }) {
     string full = Path.GetFullPath(Path.Combine(root, sub));
     if (seen.Add(full) && Directory.Exists(full)) yield return full;
    }
   }
  }

  static string ExtractUserProfileFromPath(string targetPath) {
   if (string.IsNullOrWhiteSpace(targetPath)) return null;
   try {
    string full = Path.GetFullPath(targetPath);
    int idx = full.IndexOf(@"\Users\", StringComparison.OrdinalIgnoreCase);
    if (idx < 0) return null;
    int start = idx + @"\Users\".Length;
    int next = full.IndexOf('\\', start);
    if (next <= start) return null;
    string user = full.Substring(start, next - start);
    if (string.Equals(user, "Public", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(user, "Default", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(user, "Default User", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(user, "All Users", StringComparison.OrdinalIgnoreCase)) return null;
    string profile = full.Substring(0, next);
    return Directory.Exists(profile) ? profile : null;
   } catch {
    return null;
   }
  }

  static bool ClearElectronCaches(PatchTargetId targetId, PatchExecutionOptions options, string targetPath, out string warningNote) {
   warningNote = null;
   // AG-P1-15: Never delete user-writable %AppData% cache directories from an elevated worker;
   // the non-elevated parent clears Electron caches after elevated Apply/Restore returns.
   if (Program.IsAdmin() && options.CacheRootsOverride == null && options.AdmittedReceipt != null) {
    return false;
   }
   bool clearedAny = false;
   var failedDirs = new List<string>();
   foreach (string dir in GetElectronCacheDirs(targetId, options, targetPath).ToArray()) {
    try {
     PatcherNativeIo.VerifyNoReparseInPath(dir, allowMissingTail: false);
     Directory.Delete(dir, recursive: true);
     clearedAny = true;
    } catch {
     failedDirs.Add(Path.GetFileName(dir));
    }
   }
   if (failedDirs.Count > 0) {
    warningNote = L.T("Кэш Electron не удалось полностью очистить; закройте редактор и повторите запуск.");
   }
   return clearedAny;
  }

  internal static PatchOperationResult Fail(
   PatchTargetId targetId,
   PatchState state,
   string code,
   string message,
   string targetPath,
   string ruleId,
   string beforeSha,
   long generation = 0
  ) => new PatchOperationResult(
   false, targetId, state, code, message, targetPath, ruleId, beforeSha, beforeSha, generation, false, Program.IsAdmin(), PatcherMessages.ServerLimitationNote
  );
 }
}
