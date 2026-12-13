using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AntigravityGeminiDns {
 public enum PatchTargetId {
  Antigravity,
  AntigravityIde,
  CliAgy,
  ClaudeCli,
  ClaudeDesktop,
  Cline
 }

 public enum PatchState {
  NotInstalled,
  Unpatched,
  Patched,
  ExternalPatch,
  StaleAfterUpdate,
  IncompatibleVersion,
  RecoveryNeeded
 }

  public enum PatchSignatureState {
   NotApplicable,
   NotSigned,
   Valid,
   InvalidOrTampered
  }

  public enum PatchExternalBackupState {
   None,
   VerifiedOriginal,
   AlreadyPatched,
   StaleOrMismatched,
   Unreadable,
   ReparseRejected
  }

 public enum PatchKind {
  BinaryFixedLength,
  TextReplace,
  JsonEnvMerge
 }

 public static class PatcherCodes {
  public const string NoVerifiedRuleForBuild = "NoVerifiedRuleForBuild";
  public const string NotInstalled = "NOT_INSTALLED";
  public const string TargetInUse = "TARGET_IN_USE";
  public const string SymlinkOrReparseRejected = "REPARSE_POINT_REJECTED";
  public const string OutsideAllowlist = "OUTSIDE_ALLOWLIST";
  public const string TargetChangedSinceScan = "TARGET_CHANGED_SINCE_SCAN";
  public const string AlreadyPatched = "ALREADY_PATCHED";
  public const string ExternalPatchDetected = "EXTERNAL_PATCH_DETECTED";
  public const string UnknownVersion = "UNKNOWN_VERSION";
  public const string StaleAfterUpdate = "STALE_AFTER_UPDATE";
  public const string PartialPatchDetected = "PARTIAL_PATCH_DETECTED";
  public const string AmbiguousMatch = "AMBIGUOUS_PATCH_MATCH";
  public const string NoBackupAvailable = "NO_BACKUP_AVAILABLE";
  public const string VaultCasMismatch = "VAULT_CAS_MISMATCH";
  public const string VaultUntrustedAcl = "VAULT_UNTRUSTED_ACL";
  public const string PatcherLockContention = "PATCHER_LOCK_CONTENTION";
  public const string ElevationRequired = "PATCHER_ELEVATION_REQUIRED";
  public const string ElevationCancelled = "PATCHER_UAC_CANCELLED";
  public const string ElevationExpired = "PATCHER_ELEVATION_EXPIRED";
  public const string ElevationTimeout = "PATCHER_ELEVATION_TIMEOUT";
  public const string ElevationStartFailed = "PATCHER_ELEVATION_START_FAILED";
  public const string PendingOperationUnresolved = "PATCHER_OPERATION_UNCONFIRMED";
  public const string PendingOperationInProgress = "PATCHER_OPERATION_IN_PROGRESS";
  public const string PostWriteVerifyFailed = "POST_WRITE_VERIFY_FAILED";
  public const string InvalidRule = "INVALID_PATCH_RULE";
  public const string AuthBypassForbidden = "AUTH_BYPASS_RULE_FORBIDDEN";
  public const string VersionMismatch = "VERSION_MISMATCH";
  public const string ReadFailed = "TARGET_READ_FAILED";
  public const string InsufficientSpace = "INSUFFICIENT_DISK_SPACE";
  public const string Applied = "PATCH_APPLIED";
  public const string Restored = "PATCH_RESTORED";
  public const string DryRunReady = "DRY_RUN_READY";
 }

 public static class PatcherMessages {
  public static string StateLabel(PatchState state) => state switch {
   PatchState.NotInstalled => L.T("Приложение не найдено"),
   PatchState.Unpatched => L.T("Патч доступен"),
   PatchState.Patched => L.T("Патч применён"),
   PatchState.ExternalPatch => L.T("Патч применён (внешне)"),
   PatchState.StaleAfterUpdate => L.T("Устарело"),
   PatchState.IncompatibleVersion => L.T("Патч недоступен"),
   PatchState.RecoveryNeeded => L.T("Требуется восстановление"),
   _ => state.ToString()
  };

  public static string NoVerifiedRuleMessage => L.T("Нет подтверждённого правила для данной версии");

  public static string PurposeNote => L.T("Локальный обход региональных ограничений.");

  public static string ServerLimitationNote => L.T("Локальный обход региональных ограничений. Серверные ошибки HTTP 403/500 и ограничения аккаунта не обходит.");
 }

 public sealed record PatchTargetDescriptor(
  PatchTargetId Id,
  string DisplayName,
  string RelativeBinaryHint,
  bool IsElectronJs
 );

 public static class PatchTargetCatalog {
  public static readonly ImmutableArray<PatchTargetDescriptor> All = ImmutableArray.Create(
   new PatchTargetDescriptor(PatchTargetId.Antigravity, "Antigravity", @"resources\bin\language_server.exe", false),
   new PatchTargetDescriptor(PatchTargetId.AntigravityIde, "AG IDE", @"resources\app\out\main.js", true),
   new PatchTargetDescriptor(PatchTargetId.CliAgy, "CLI (agy)", "agy.exe", false),
   new PatchTargetDescriptor(PatchTargetId.ClaudeCli, "Claude CLI", @".claude\settings.json", true),
   new PatchTargetDescriptor(PatchTargetId.ClaudeDesktop, "Claude Desktop", @"Claude\claude_desktop_config.json", true),
   new PatchTargetDescriptor(PatchTargetId.Cline, "Cline", @".cline\data\settings\global-settings.json", true)
  );

  public static PatchTargetDescriptor Get(PatchTargetId id) {
   foreach (var item in All) {
    if (item.Id == id) return item;
   }
   throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown patch target.");
  }

  public static bool TryParseId(string raw, out PatchTargetId id) {
   id = PatchTargetId.Antigravity;
   if (string.IsNullOrWhiteSpace(raw)) return false;
   switch (raw.Trim().ToLowerInvariant()) {
    case "antigravity":
    case "manager":
    case "language_server":
     id = PatchTargetId.Antigravity;
     return true;
    case "antigravityide":
    case "antigravity-ide":
    case "ide":
     id = PatchTargetId.AntigravityIde;
     return true;
    case "cliagy":
    case "cli-agy":
    case "cli":
    case "agy":
     id = PatchTargetId.CliAgy;
     return true;
    case "claudecli":
    case "claude-cli":
    case "claude":
     id = PatchTargetId.ClaudeCli;
     return true;
    case "claudedesktop":
    case "claude-desktop":
     id = PatchTargetId.ClaudeDesktop;
     return true;
    case "cline":
     id = PatchTargetId.Cline;
     return true;
    default:
     return false;
   }
  }
 }

 public sealed record PatchByteSite(
  string SiteId,
  string PatternHex,
  int PatchOffset,
  string ExpectedOriginalHex,
  string ReplacementHex,
  bool AllowMultiple,
  string Architecture = "any"
 );

 public sealed record PatchTextReplacement(
  string SiteId,
  string SearchText,
  string ReplaceText,
  bool AllowMultiple,
  bool IsRegex = false,
  string PatchedMarker = null
 );

 public sealed record PatchRule(
  string Id,
  PatchTargetId TargetId,
  string DisplayName,
  string Description,
  string MinVersion,
  string MaxVersion,
  PatchKind Kind,
  ImmutableArray<PatchByteSite> ByteSites,
  ImmutableArray<PatchTextReplacement> TextReplacements,
  bool RequiresVerifiedBuild = true,
  bool IsBuiltIn = false
 );

 public sealed record PatchRuleSummary(
  string RuleId,
  string DisplayName,
  string Description,
  bool Compatible,
  string CompatibilityNote
 );

 public sealed record PatchTargetStatus(
  PatchTargetId TargetId,
  string DisplayName,
  PatchState State,
  string StateLabel,
  string TargetPath,
  string Version,
  string VersionSource,
  string CurrentSha256,
  long FileSize,
  bool WritableByCurrentUser,
  bool RequiresElevation,
  bool HasVaultBackup,
  string ActiveRuleId,
  string ReasonCode,
  string Message,
  string LimitationNote,
  ImmutableArray<PatchRuleSummary> AvailableRules,
  PatchSignatureState SignatureState = PatchSignatureState.NotApplicable,
  string SignatureDetail = null,
  ImmutableArray<string> AdditionalPaths = default,
  string Architecture = null,
  bool SignatureMatched = false,
  PatchExternalBackupState ExternalBackupState = PatchExternalBackupState.None,
  string ExternalBackupPath = null,
  string VaultBackupSha256 = null,
  bool IsCustomPath = false,
  bool UpdatedSinceLastPatch = false
 ) {
  public ImmutableArray<string> AdditionalPaths { get; init; } = AdditionalPaths.IsDefault ? ImmutableArray<string>.Empty : AdditionalPaths;
  public bool CanApply => State == PatchState.Unpatched && AvailableRules.Any(r => r.Compatible);
  public bool CanRestore => (HasVaultBackup && (State == PatchState.Patched || State == PatchState.RecoveryNeeded)) ||
                            (State == PatchState.ExternalPatch && ExternalBackupState == PatchExternalBackupState.VerifiedOriginal);
  public bool CanDryRun => State == PatchState.Unpatched && AvailableRules.Any(r => r.Compatible);
  public bool CanInspect => State != PatchState.NotInstalled && !string.IsNullOrWhiteSpace(TargetPath);
 }

 public sealed record PatchDiffHunk(
  string SiteId,
  long Offset,
  int Length,
  string OriginalPreview,
  string PatchedPreview
 );

 public sealed record PatchDryRunPlan(
  bool Success,
  PatchTargetId TargetId,
  string RuleId,
  string TargetPath,
  string Version,
  string OriginalSha256,
  string PredictedSha256,
  long OriginalSize,
  long PredictedSize,
  bool RequiresElevation,
  bool TargetInUse,
  ImmutableArray<PatchDiffHunk> Hunks,
  ImmutableArray<string> CacheDirectoriesToClear,
  string ReasonCode,
  string Message,
  string Architecture = null,
  bool SignatureMatched = false,
  bool IsAlreadyPatched = false,
  PatchSignatureState SignatureState = PatchSignatureState.NotApplicable,
  bool HasVaultBackup = false,
  PatchExternalBackupState ExternalBackupState = PatchExternalBackupState.None,
  string ExternalBackupPath = null
 );

 public sealed record PatchOperationResult(
  bool Success,
  PatchTargetId TargetId,
  PatchState ResultingState,
  string ReasonCode,
  string Message,
  string TargetPath,
  string RuleId,
  string BeforeSha256,
  string AfterSha256,
  long JournalGeneration,
  bool CacheCleared,
  bool Elevated,
  string LimitationNote
 );

 internal sealed record CompiledByteSite(
  PatchByteSite Site,
  byte?[] UnpatchedMask,
  byte?[] PatchedMask,
  byte?[] ExpectedOriginalMask,
  byte[] Replacement
 );

 internal static class PatcherJson {
  internal static readonly JsonSerializerOptions Options = CreateOptions();

  static JsonSerializerOptions CreateOptions() {
   var opts = new JsonSerializerOptions {
    IncludeFields = true,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true
   };
   opts.Converters.Add(new JsonStringEnumConverter());
   return opts;
  }
 }

 public sealed class PatchRuleCatalog {
  static readonly string[] ForbiddenAuthMarkers = {
   "hasValidAuth",
   "isChannelChanged"
  };

  // Clean-room verified regional-restriction bypass rules.
  // Any unknown or modified binary without a verified anchor fails closed with NoVerifiedRuleForBuild.
  public static readonly PatchRuleCatalog BuiltIn = new PatchRuleCatalog(new[] {
   new PatchRule(
    Id: "antigravity-ls-region-x64",
    TargetId: PatchTargetId.Antigravity,
    DisplayName: "x64 · Обход региона (language_server)",
    Description: "Обход регионального ограничения клиента Antigravity (x64).",
    MinVersion: "",   // any version: the byte/text anchor below is the safety check (must match exactly)
    MaxVersion: "",
    Kind: PatchKind.BinaryFixedLength,
    ByteSites: ImmutableArray.Create(
     new PatchByteSite(
      SiteId: "ls-region-gate-x64",
      PatternHex: "80 78 08 00 74 ?? 48 8B ?? 24 ?? 48 89 ?? 60",
      PatchOffset: 0,
      ExpectedOriginalHex: "80 78 08 00 74 ??",
      ReplacementHex: "C6 40 08 01 90 90",
      AllowMultiple: false,
      Architecture: "x64"
     )
    ),
    TextReplacements: ImmutableArray<PatchTextReplacement>.Empty,
    RequiresVerifiedBuild: false,
    IsBuiltIn: true
   ),
   new PatchRule(
    Id: "antigravity-ls-region-x64-v2",
    TargetId: PatchTargetId.Antigravity,
    DisplayName: "x64 \u00b7 \u041e\u0431\u0445\u043e\u0434 \u0440\u0435\u0433\u0438\u043e\u043d\u0430 (language_server, 2.40+)",
    Description: "\u041e\u0431\u0445\u043e\u0434 \u0440\u0435\u0433\u0438\u043e\u043d\u0430\u043b\u044c\u043d\u043e\u0433\u043e \u043e\u0433\u0440\u0430\u043d\u0438\u0447\u0435\u043d\u0438\u044f \u043a\u043b\u0438\u0435\u043d\u0442\u0430 Antigravity (x64, \u0441\u0431\u043e\u0440\u043a\u0438 \u0441 disp32 \u0441\u043c\u0435\u0449\u0435\u043d\u0438\u0435\u043c).",
    MinVersion: "",   // any version: the byte anchor below is the safety check (must match exactly)
    MaxVersion: "",
    Kind: PatchKind.BinaryFixedLength,
    ByteSites: ImmutableArray.Create(
     new PatchByteSite(
      SiteId: "ls-region-gate-x64-disp32",
      // same PersonalAuthValidator.Validate gate; 2.40 widened the following mov's stack displacement to disp32
      PatternHex: "80 78 08 00 74 ?? 48 8B ?? 24 ?? ?? ?? ?? 48 89 ?? 60",
      PatchOffset: 0,
      ExpectedOriginalHex: "80 78 08 00 74 ??",
      ReplacementHex: "C6 40 08 01 90 90",
      AllowMultiple: false,
      Architecture: "x64"
     )
    ),
    TextReplacements: ImmutableArray<PatchTextReplacement>.Empty,
    RequiresVerifiedBuild: false,
    IsBuiltIn: true
   ),
   new PatchRule(
    Id: "antigravity-ide-region-js",
    TargetId: PatchTargetId.AntigravityIde,
    DisplayName: "JS · Обход региона (main.js)",
    Description: "Обход регионального флага в main.js Antigravity IDE.",
    MinVersion: "",   // any version: the byte/text anchor below is the safety check (must match exactly)
    MaxVersion: "",
    Kind: PatchKind.TextReplace,
    ByteSites: ImmutableArray<PatchByteSite>.Empty,
    TextReplacements: ImmutableArray.Create(
     new PatchTextReplacement(
      SiteId: "ide-region-gate",
      SearchText: @"(resetIsTierGCPTos\(\),)this\.[A-Za-z_$0-9]+\.isGoogleInternal\b",
      ReplaceText: "${1}true",
      AllowMultiple: true,
      IsRegex: true,
      PatchedMarker: "resetIsTierGCPTos(),true"
     )
    ),
    RequiresVerifiedBuild: false,
    IsBuiltIn: true
   ),
   new PatchRule(
    Id: "agy-cli-eligibility-x64",
    TargetId: PatchTargetId.CliAgy,
    DisplayName: "x64 · Экран региона (agy)",
    Description: "Снятие регионального экрана Eligibility Check в agy.exe (x64).",
    MinVersion: "",   // any version: the byte/text anchor below is the safety check (must match exactly)
    MaxVersion: "",
    Kind: PatchKind.BinaryFixedLength,
    ByteSites: ImmutableArray.Create(
     new PatchByteSite(
      SiteId: "agy-eligibility-x64",
      PatternHex: "48 85 C0 0F 84 ?? ?? ?? ?? 80 78 08 00 0F 85 ?? ?? ?? ??",
      PatchOffset: 9,
      ExpectedOriginalHex: "80 78 08 00",
      ReplacementHex: "48 85 C0 90",
      AllowMultiple: false,
      Architecture: "x64"
     )
    ),
    TextReplacements: ImmutableArray<PatchTextReplacement>.Empty,
    RequiresVerifiedBuild: false,
    IsBuiltIn: true
   ),
   new PatchRule(
    Id: "claude-cli-privacy-env",
    TargetId: PatchTargetId.ClaudeCli,
    DisplayName: "JSON · Privacy & Telemetry (settings.json)",
    Description: "Отключает фоновую телеметрию, отчёты об ошибках и лишний трафик Claude CLI (env).",
    MinVersion: "1.0.0",
    MaxVersion: "99.99.99",
    Kind: PatchKind.JsonEnvMerge,
    ByteSites: ImmutableArray<PatchByteSite>.Empty,
    TextReplacements: ImmutableArray.Create(
     new PatchTextReplacement("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", "", "1", false, false, null),
     new PatchTextReplacement("DISABLE_TELEMETRY", "", "1", false, false, null),
     new PatchTextReplacement("DISABLE_ERROR_REPORTING", "", "1", false, false, null)
    ),
    RequiresVerifiedBuild: true,
    IsBuiltIn: true
   ),
   new PatchRule(
    Id: "claude-desktop-privacy-env",
    TargetId: PatchTargetId.ClaudeDesktop,
    DisplayName: "JSON · Privacy & Telemetry (claude_desktop_config.json)",
    Description: "Отключает фоновую телеметрию и лишние запросы в конфигурации Claude Desktop.",
    MinVersion: "1.0.0",
    MaxVersion: "99.99.99",
    Kind: PatchKind.JsonEnvMerge,
    ByteSites: ImmutableArray<PatchByteSite>.Empty,
    TextReplacements: ImmutableArray.Create(
     new PatchTextReplacement("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", "", "1", false, false, null),
     new PatchTextReplacement("DISABLE_TELEMETRY", "", "1", false, false, null)
    ),
    RequiresVerifiedBuild: true,
    IsBuiltIn: true
   ),
   new PatchRule(
    Id: "cline-privacy-optout",
    TargetId: PatchTargetId.Cline,
    DisplayName: "JSON · Privacy & Telemetry (global-settings.json)",
    Description: "Отключает телеметрию Cline (настольное приложение и CLI): telemetryOptOut = true.",
    MinVersion: "1.0.0",
    MaxVersion: "99.99.99",
    Kind: PatchKind.JsonEnvMerge,
    ByteSites: ImmutableArray<PatchByteSite>.Empty,
    TextReplacements: ImmutableArray.Create(
     // "/" prefix = top-level key (not env); "true"/"false" are written as JSON booleans
     new PatchTextReplacement("/telemetryOptOut", "", "true", false, false, null)
    ),
    RequiresVerifiedBuild: true,
    IsBuiltIn: true
   )
  });

  public ImmutableArray<PatchRule> Rules { get; }

  public PatchRuleCatalog(IEnumerable<PatchRule> rules) {
   var list = ImmutableArray.CreateBuilder<PatchRule>();
   var seen = new HashSet<string>(StringComparer.Ordinal);
   if (rules != null) {
    foreach (var rule in rules) {
     if (rule == null) throw new ArgumentException("Null patch rule entry.");
     if (!ValidateRule(rule, out string error)) throw new ArgumentException(error, nameof(rules));
     if (!seen.Add(rule.Id)) throw new ArgumentException("Duplicate patch rule id: " + rule.Id, nameof(rules));
     list.Add(rule);
    }
   }
   Rules = list.ToImmutable();
  }

  public PatchRule Find(string id) {
   if (string.IsNullOrWhiteSpace(id)) return null;
   foreach (var r in Rules) {
    if (string.Equals(r.Id, id.Trim(), StringComparison.Ordinal)) return r;
   }
   return null;
  }

  public IEnumerable<PatchRule> ForTarget(PatchTargetId targetId) {
   foreach (var r in Rules) {
    if (r.TargetId == targetId) yield return r;
   }
  }

  sealed class ExternalRuleEnvelope {
   public int Schema { get; set; }
   public List<PatchRule> Rules { get; set; }
  }

  public static PatchRuleCatalog FromJson(string json) {
   if (string.IsNullOrWhiteSpace(json)) throw new FormatException("Empty patch rule catalog JSON.");
   if (json.Length > 512 * 1024) throw new FormatException("Patch rule catalog exceeds 512 KiB limit.");
   var envelope = JsonSerializer.Deserialize<ExternalRuleEnvelope>(json, PatcherJson.Options);
   if (envelope == null || envelope.Schema != 1 || envelope.Rules == null) {
    throw new FormatException("Patch rule catalog requires Schema = 1 and a Rules array.");
   }
   return new PatchRuleCatalog(envelope.Rules.Select(r => r with { IsBuiltIn = false }));
  }

  public static bool ValidateRule(PatchRule rule, out string error) {
   error = null;
   if (rule == null) { error = "Rule is null."; return false; }
   if (string.IsNullOrWhiteSpace(rule.Id) || !Regex.IsMatch(rule.Id, "^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.CultureInvariant)) {
    error = "Invalid rule id: " + (rule.Id ?? "<null>");
    return false;
   }
   if (!Enum.IsDefined(typeof(PatchTargetId), rule.TargetId)) {
    error = "Invalid target id on rule " + rule.Id;
    return false;
   }
   if (string.IsNullOrWhiteSpace(rule.DisplayName)) {
    error = "Missing DisplayName on rule " + rule.Id;
    return false;
   }
   if (!string.IsNullOrWhiteSpace(rule.MinVersion) && !TryParseNormalizedVersion(rule.MinVersion, out _)) {
    error = "Invalid MinVersion on rule " + rule.Id;
    return false;
   }
   if (!string.IsNullOrWhiteSpace(rule.MaxVersion) && !TryParseNormalizedVersion(rule.MaxVersion, out _)) {
    error = "Invalid MaxVersion on rule " + rule.Id;
    return false;
   }

   if (rule.Kind == PatchKind.BinaryFixedLength) {
    if (rule.ByteSites.IsDefaultOrEmpty) {
     error = "Binary rule requires at least one byte site: " + rule.Id;
     return false;
    }
    var siteIds = new HashSet<string>(StringComparer.Ordinal);
    foreach (var site in rule.ByteSites) {
     if (!TryCompileByteSite(site, out _, out string siteError)) {
      error = $"Rule {rule.Id}: {siteError}";
      return false;
     }
     if (!siteIds.Add(site.SiteId)) {
      error = $"Rule {rule.Id}: duplicate SiteId {site.SiteId}";
      return false;
     }
    }
    return true;
   }

   if (rule.Kind == PatchKind.TextReplace) {
    if (rule.TextReplacements.IsDefaultOrEmpty) {
     error = "Text rule requires at least one replacement: " + rule.Id;
     return false;
    }
    var siteIds = new HashSet<string>(StringComparer.Ordinal);
    foreach (var tr in rule.TextReplacements) {
     if (tr == null || string.IsNullOrWhiteSpace(tr.SiteId)) {
      error = $"Rule {rule.Id}: invalid text replacement site id.";
      return false;
     }
     if (!siteIds.Add(tr.SiteId)) {
      error = $"Rule {rule.Id}: duplicate SiteId {tr.SiteId}";
      return false;
     }
     if (string.IsNullOrEmpty(tr.SearchText) || tr.ReplaceText == null || string.Equals(tr.SearchText, tr.ReplaceText, StringComparison.Ordinal)) {
      error = $"Rule {rule.Id}/{tr.SiteId}: SearchText and ReplaceText must be non-empty and distinct.";
      return false;
     }
     if (tr.IsRegex) {
      try {
       _ = new Regex(tr.SearchText, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
      } catch (ArgumentException ex) {
       error = $"Rule {rule.Id}/{tr.SiteId}: invalid regex SearchText: {ex.Message}";
       return false;
      }
      if (string.IsNullOrEmpty(tr.PatchedMarker) && tr.ReplaceText.Contains('$')) {
       error = $"Rule {rule.Id}/{tr.SiteId}: regex replacement with capture refs requires PatchedMarker.";
       return false;
      }
     }
     if (ContainsForbiddenAuthMarker(tr.SearchText) || ContainsForbiddenAuthMarker(tr.ReplaceText) || ContainsForbiddenAuthMarker(tr.PatchedMarker)) {
      error = $"{PatcherCodes.AuthBypassForbidden}: rule {rule.Id} references prohibited auth/update bypass identifiers.";
      return false;
     }
    }
    return true;
   }

   if (rule.Kind == PatchKind.JsonEnvMerge) {
    if (rule.TextReplacements.IsDefaultOrEmpty) {
     error = "JsonEnvMerge rule requires at least one entry: " + rule.Id;
     return false;
    }
    var siteIds = new HashSet<string>(StringComparer.Ordinal);
    foreach (var tr in rule.TextReplacements) {
     if (tr == null || string.IsNullOrWhiteSpace(tr.SiteId) || tr.ReplaceText == null) {
      error = $"Rule {rule.Id}: invalid JsonEnvMerge entry.";
      return false;
     }
     if (!siteIds.Add(tr.SiteId)) {
      error = $"Rule {rule.Id}: duplicate SiteId {tr.SiteId}";
      return false;
     }
     if (ContainsForbiddenAuthMarker(tr.SiteId) || ContainsForbiddenAuthMarker(tr.ReplaceText)) {
      error = $"{PatcherCodes.AuthBypassForbidden}: rule {rule.Id} references prohibited auth/update bypass identifiers.";
      return false;
     }
    }
    return true;
   }

   error = "Unsupported PatchKind on rule " + rule.Id;
   return false;
  }

  internal static bool ContainsForbiddenAuthMarker(string text) {
   if (string.IsNullOrEmpty(text)) return false;
   foreach (var marker in ForbiddenAuthMarkers) {
    if (text.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0) return true;
   }
   return false;
  }

  internal static bool TryCompileByteSite(PatchByteSite site, out CompiledByteSite compiled, out string error) {
   compiled = null;
   error = null;
   if (site == null || string.IsNullOrWhiteSpace(site.SiteId)) { error = "Missing SiteId."; return false; }
   if (!TryParseHexMask(site.PatternHex, out byte?[] mask, out string maskErr)) { error = maskErr; return false; }
   if (!TryParseHexMask(site.ExpectedOriginalHex, out byte?[] origMask, out string origErr)) { error = "ExpectedOriginalHex: " + origErr; return false; }
   if (!TryParseExactHex(site.ReplacementHex, out byte[] repl, out string replErr)) { error = "ReplacementHex: " + replErr; return false; }

   int fixedCount = mask.Count(b => b.HasValue);
   if (fixedCount < 4) { error = $"Site {site.SiteId} must contain at least 4 fixed pattern bytes."; return false; }
   if (origMask.Length == 0 || origMask.Length != repl.Length) {
    error = $"Site {site.SiteId} must preserve exact byte length (orig={origMask.Length}, repl={repl.Length}).";
    return false;
   }
   if (origMask.Count(b => b.HasValue) == 0) {
    error = $"Site {site.SiteId} ExpectedOriginalHex must contain at least one fixed byte.";
    return false;
   }
   bool allSame = true;
   for (int i = 0; i < origMask.Length; i++) {
    if (!origMask[i].HasValue || origMask[i].Value != repl[i]) { allSame = false; break; }
   }
   if (allSame) {
    error = $"Site {site.SiteId} ReplacementHex must differ from ExpectedOriginalHex.";
    return false;
   }
   if (site.PatchOffset < 0 || site.PatchOffset + origMask.Length > mask.Length) {
    error = $"Site {site.SiteId} PatchOffset {site.PatchOffset} out of pattern bounds {mask.Length}.";
    return false;
   }
   for (int i = 0; i < origMask.Length; i++) {
    byte? maskByte = mask[site.PatchOffset + i];
    byte? origByte = origMask[i];
    if (maskByte.HasValue && origByte.HasValue && maskByte.Value != origByte.Value) {
     error = $"Site {site.SiteId} ExpectedOriginalHex mismatches fixed PatternHex byte at +{i}.";
     return false;
    }
   }

   string origAscii = Encoding.ASCII.GetString(origMask.Select(b => b ?? (byte)0).ToArray());
   string replAscii = Encoding.ASCII.GetString(repl);
   if (ContainsForbiddenAuthMarker(origAscii) || ContainsForbiddenAuthMarker(replAscii)) {
    error = $"{PatcherCodes.AuthBypassForbidden}: site {site.SiteId} contains prohibited auth/update bypass bytes.";
    return false;
   }

   var patchedMask = (byte?[])mask.Clone();
   for (int i = 0; i < repl.Length; i++) {
    patchedMask[site.PatchOffset + i] = repl[i];
   }
   compiled = new CompiledByteSite(site, mask, patchedMask, origMask, repl);
   return true;
  }

  static bool TryParseHexMask(string hex, out byte?[] bytes, out string error) {
   bytes = null;
   error = null;
   if (string.IsNullOrWhiteSpace(hex)) { error = "PatternHex is empty."; return false; }
   string[] tokens = hex.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
   if (tokens.Length == 0) { error = "PatternHex has no tokens."; return false; }
   var result = new byte?[tokens.Length];
   for (int i = 0; i < tokens.Length; i++) {
    string t = tokens[i];
    if (t == "??" || t == "?") {
     result[i] = null;
     continue;
    }
    if (t.Length != 2 || !byte.TryParse(t, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte b)) {
     error = "Invalid PatternHex token: " + t;
     return false;
    }
    result[i] = b;
   }
   bytes = result;
   return true;
  }

  static bool TryParseExactHex(string hex, out byte[] bytes, out string error) {
   bytes = null;
   error = null;
   if (string.IsNullOrWhiteSpace(hex)) { error = "Empty hex string."; return false; }
   string[] tokens = hex.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
   if (tokens.Length == 0) { error = "Empty hex tokens."; return false; }
   var result = new byte[tokens.Length];
   for (int i = 0; i < tokens.Length; i++) {
    string t = tokens[i];
    if (t.Length != 2 || !byte.TryParse(t, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte b)) {
     error = "Invalid exact hex token: " + t;
     return false;
    }
    result[i] = b;
   }
   bytes = result;
   return true;
  }

  internal static bool TryParseNormalizedVersion(string raw, out Version version) {
   version = null;
   if (string.IsNullOrWhiteSpace(raw)) return false;
   string trimmed = raw.Trim();
   int plus = trimmed.IndexOf('+');
   if (plus >= 0) trimmed = trimmed.Substring(0, plus);
   int dash = trimmed.IndexOf('-');
   if (dash >= 0) trimmed = trimmed.Substring(0, dash);
   var m = Regex.Match(trimmed, @"^(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?$");
   if (!m.Success) return false;
   int major = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
   int minor = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
   int build = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
   int rev = m.Groups[4].Success ? int.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
   version = new Version(major, minor, build, rev);
   return true;
  }

  internal static bool IsVersionCompatible(PatchRule rule, string detectedVersion, out string note) {
   note = null;
   bool hasMin = !string.IsNullOrWhiteSpace(rule.MinVersion);
   bool hasMax = !string.IsNullOrWhiteSpace(rule.MaxVersion);
   if (!hasMin && !hasMax && !rule.RequiresVerifiedBuild) return true;
   if (!TryParseNormalizedVersion(detectedVersion, out var actual)) {
    note = L.T("Версия приложения не определена для проверки совместимости.");
    return false;
   }
   if (hasMin && TryParseNormalizedVersion(rule.MinVersion, out var min) && actual < min) {
    note = L.F("Требуется версия не ниже {0} (обнаружена {1}).", rule.MinVersion, detectedVersion);
    return false;
   }
   if (hasMax && TryParseNormalizedVersion(rule.MaxVersion, out var max) && actual > max) {
    note = L.F("Поддерживается версия до {0} (обнаружена {1}).", rule.MaxVersion, detectedVersion);
    return false;
   }
   return true;
  }
 }
}
