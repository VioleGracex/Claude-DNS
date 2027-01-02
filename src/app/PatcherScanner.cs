using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 public sealed class PatchScanOptions {
  public string FixtureRoot { get; init; }
  public string VaultRoot { get; init; }
  public string PendingRoot { get; init; }
  public string ReceiptRoot { get; init; }
  public bool IncludeHostPaths { get; init; } = true;
  public PatchRuleCatalog Catalog { get; init; }
  public string TargetPathOverride { get; init; }
  public IReadOnlyDictionary<PatchTargetId, string> TargetPathOverrides { get; init; }

  internal string GetTargetPathOverride(PatchTargetId id) {
   if (!string.IsNullOrWhiteSpace(TargetPathOverride)) return TargetPathOverride;
   if (TargetPathOverrides != null && TargetPathOverrides.TryGetValue(id, out string p) && !string.IsNullOrWhiteSpace(p)) return p;
   return null;
  }
 }

 internal sealed record DiscoveredTarget(
  PatchTargetId TargetId,
  string Path,
  string Version,
  string VersionSource,
  string ReparseErrorPath,
  ImmutableArray<string> AdditionalPaths = default,
  bool IsCustomPath = false,
  string MissingCustomPath = null
 ) {
  public ImmutableArray<string> AdditionalPaths { get; init; } = AdditionalPaths.IsDefault ? ImmutableArray<string>.Empty : AdditionalPaths;
 }

 internal sealed record PatchEditAction(
  string SiteId,
  int Offset,
  byte[] OriginalBytes,
  byte[] ReplacementBytes
 );

 internal sealed record RuleEvaluation(
  PatchRule Rule,
  bool Compatible,
  bool IsAlreadyPatched,
  bool IsPartial,
  string ReasonCode,
  string Note,
  ImmutableArray<PatchEditAction> Edits,
  byte[] PredictedBytes,
  ImmutableArray<PatchDiffHunk> Hunks,
  string Architecture = null,
  bool SignatureMatched = false
 );

 internal static class AsarReader {
  const uint MaxHeaderBytes = 16 * 1024 * 1024;
  const int MaxEntryBytes = 4 * 1024 * 1024;

  public static string TryReadPackageVersion(string asarPath) {
   byte[] pkg = TryReadFile(asarPath, new[] { "package.json" });
   if (pkg == null) return null;
   return PatchScanner.TryParseVersionFromPackageJsonBytes(pkg);
  }

  public static byte[] TryReadFile(string asarPath, params string[] relativeSegments) {
   if (string.IsNullOrWhiteSpace(asarPath) || relativeSegments == null || relativeSegments.Length == 0) return null;
   if (!File.Exists(asarPath)) return null;

   PatcherNativeIo.VerifyNoReparseInPath(asarPath, allowMissingTail: false);
   using var fs = new FileStream(asarPath, FileMode.Open, FileAccess.Read, FileShare.Read);
   if (fs.Length < 16) return null;

   using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
   uint sizePicklePayload = br.ReadUInt32();
   uint headerSize = br.ReadUInt32();
   uint headerPicklePayload = br.ReadUInt32();
   uint jsonByteLength = br.ReadUInt32();

   if (sizePicklePayload != 4) return null;
   if (headerSize < 8 || headerSize > MaxHeaderBytes) return null;
   if (headerPicklePayload < 4 || headerPicklePayload > headerSize - 4) return null;
   if (jsonByteLength == 0 || jsonByteLength > headerPicklePayload - 4) return null;

   long payloadBase = 8L + headerSize;
   if (payloadBase > fs.Length || 16L + jsonByteLength > fs.Length) return null;

   byte[] jsonBytes = br.ReadBytes(checked((int)jsonByteLength));
   if (jsonBytes.Length != jsonByteLength) return null;

   using var doc = JsonDocument.Parse(jsonBytes);
   JsonElement current = doc.RootElement;
   foreach (string seg in relativeSegments) {
    if (current.ValueKind != JsonValueKind.Object ||
        !current.TryGetProperty("files", out var files) ||
        files.ValueKind != JsonValueKind.Object ||
        !files.TryGetProperty(seg, out current)) {
     return null;
    }
   }

   if (current.ValueKind != JsonValueKind.Object) return null;
   if (current.TryGetProperty("unpacked", out var unpacked) && unpacked.ValueKind == JsonValueKind.True) {
    string unpackedRoot = asarPath + ".unpacked";
    string unpackedFile = Path.GetFullPath(Path.Combine(new[] { unpackedRoot }.Concat(relativeSegments).ToArray()));
    if (!PatchScanner.IsSubPath(unpackedRoot, unpackedFile) || !File.Exists(unpackedFile)) return null;
    try {
     byte[] unpackedBytes = PatcherNativeIo.ReadAllBytesSafe(unpackedFile, out _);
     return unpackedBytes.Length <= MaxEntryBytes ? unpackedBytes : null;
    } catch { return null; }
   }
   if (!current.TryGetProperty("size", out var sizeEl) || !sizeEl.TryGetInt32(out int size)) return null;
   if (!current.TryGetProperty("offset", out var offEl) || offEl.ValueKind != JsonValueKind.String) return null;
   if (!long.TryParse(offEl.GetString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long relOffset)) return null;
   if (size < 0 || size > MaxEntryBytes || relOffset < 0) return null;

   long absOffset = payloadBase + relOffset;
   if (absOffset < payloadBase || absOffset + size > fs.Length) return null;

   fs.Seek(absOffset, SeekOrigin.Begin);
   byte[] content = new byte[size];
   int readTotal = 0;
   while (readTotal < size) {
    int n = fs.Read(content, readTotal, size - readTotal);
    if (n <= 0) break;
    readTotal += n;
   }
   return readTotal == size ? content : null;
  }
 }

 internal static class PatchRuleEvaluator {
  public static RuleEvaluation EvaluateBytesOnly(PatchRule rule, byte[] targetBytes, bool computePredictedBytes = true) {
   return EvaluateBytesOnlyCore(rule, targetBytes, computePredictedBytes);
  }
  public static RuleEvaluation EvaluateBytesOnlyCore(PatchRule rule, byte[] targetBytes, bool computePredictedBytes) {
   if (rule == null) throw new ArgumentNullException(nameof(rule));
   string arch = rule.Kind == PatchKind.BinaryFixedLength ? (DetectPeArchitecture(targetBytes) ?? "unknown") : rule.Kind == PatchKind.JsonEnvMerge ? "JSON" : "JS";
   var res = rule.Kind switch {
    PatchKind.BinaryFixedLength => EvaluateBinary(rule, targetBytes, computePredictedBytes),
    PatchKind.JsonEnvMerge => EvaluateJsonEnvMerge(rule, targetBytes, computePredictedBytes),
    _ => EvaluateText(rule, targetBytes, computePredictedBytes)
   };
   bool sigMatched = res.IsAlreadyPatched || res.Compatible || res.IsPartial;
   return res with { Architecture = arch, SignatureMatched = sigMatched };
  }

  public static RuleEvaluation Evaluate(PatchRule rule, byte[] targetBytes, string detectedVersion, bool computePredictedBytes = true) {
   if (rule == null) throw new ArgumentNullException(nameof(rule));
   var byteEval = EvaluateBytesOnly(rule, targetBytes, computePredictedBytes);
   if (!PatchRuleCatalog.IsVersionCompatible(rule, detectedVersion, out string verNote)) {
    string verCode = string.IsNullOrWhiteSpace(detectedVersion) ? PatcherCodes.UnknownVersion : PatcherCodes.VersionMismatch;
    if (string.IsNullOrWhiteSpace(detectedVersion) && byteEval.SignatureMatched && !byteEval.IsAlreadyPatched) {
     verNote = L.T("Сигнатура найдена, но версия файла не определена (применение заблокировано политикой проверки версии).");
    }
    return new RuleEvaluation(
     rule,
     Compatible: false,
     IsAlreadyPatched: byteEval.IsAlreadyPatched,
     IsPartial: byteEval.IsPartial,
     ReasonCode: verCode,
     Note: verNote,
     Edits: ImmutableArray<PatchEditAction>.Empty,
     PredictedBytes: (computePredictedBytes && byteEval.IsAlreadyPatched) ? targetBytes : null,
     Hunks: ImmutableArray<PatchDiffHunk>.Empty,
     Architecture: byteEval.Architecture,
     SignatureMatched: byteEval.SignatureMatched
    );
   }

   return byteEval;
  }

  internal static string DetectPeArchitecture(byte[] data) {
   if (data == null || data.Length < 0x40 || data[0] != 0x4D || data[1] != 0x5A) return null;
   int peOff = BitConverter.ToInt32(data, 0x3C);
   if (peOff < 0x40 || peOff + 6 > data.Length) return null;
   if (data[peOff] != 0x50 || data[peOff + 1] != 0x45 || data[peOff + 2] != 0 || data[peOff + 3] != 0) return null;
   ushort machine = BitConverter.ToUInt16(data, peOff + 4);
   return machine switch {
    0x8664 => "x64",
    0xAA64 => "arm64",
    0x014C => "x86",
    _ => "unknown"
   };
  }

  static RuleEvaluation EvaluateBinary(PatchRule rule, byte[] data, bool computePredictedBytes) {
   string peArch = DetectPeArchitecture(data);
   var applicableSites = rule.ByteSites
    .Where(s => string.IsNullOrWhiteSpace(s.Architecture) ||
                string.Equals(s.Architecture, "any", StringComparison.OrdinalIgnoreCase) ||
                (peArch != null && string.Equals(s.Architecture, peArch, StringComparison.OrdinalIgnoreCase)))
    .ToList();

   if (applicableSites.Count == 0) {
    return new RuleEvaluation(rule, false, false, false, PatcherCodes.NoVerifiedRuleForBuild,
     L.T("Архитектура бинарного файла не поддерживается."),
     ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
   }

   var edits = new List<PatchEditAction>();
   var hunks = new List<PatchDiffHunk>();
   int unpatchedSiteHits = 0;
   int patchedSiteHits = 0;

   foreach (var site in applicableSites) {
    if (!PatchRuleCatalog.TryCompileByteSite(site, out var compiled, out string err)) {
     return new RuleEvaluation(rule, false, false, false, PatcherCodes.InvalidRule, err, ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
    }

    var unpatchedMatches = FindMaskMatches(data, compiled.UnpatchedMask, site.PatchOffset, compiled.ExpectedOriginalMask);
    var patchedExactMask = compiled.Replacement.Select(b => (byte?)b).ToArray();
    var patchedMatches = FindMaskMatches(data, compiled.PatchedMask, site.PatchOffset, patchedExactMask);

    if (!site.AllowMultiple && (unpatchedMatches.Count > 1 || patchedMatches.Count > 1)) {
     return new RuleEvaluation(rule, false, false, false, PatcherCodes.AmbiguousMatch,
      L.F("Сигнатура {0} найдена неоднократно; правило требует точного совпадения.", site.SiteId),
      ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
    }

    if (unpatchedMatches.Count > 0 && patchedMatches.Count > 0) {
     return new RuleEvaluation(rule, false, false, true, PatcherCodes.PartialPatchDetected,
      L.F("Обнаружен частичный патч на участке {0}.", site.SiteId),
      ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
    }

    if (unpatchedMatches.Count > 0) {
     unpatchedSiteHits++;
     foreach (int matchStart in unpatchedMatches) {
      int editOffset = matchStart + site.PatchOffset;
      byte[] actualOriginal = new byte[compiled.Replacement.Length];
      Buffer.BlockCopy(data, editOffset, actualOriginal, 0, actualOriginal.Length);
      edits.Add(new PatchEditAction(site.SiteId, editOffset, actualOriginal, compiled.Replacement));
      hunks.Add(new PatchDiffHunk(
       site.SiteId,
       editOffset,
       actualOriginal.Length,
       FormatHexPreview(actualOriginal),
       FormatHexPreview(compiled.Replacement)
      ));
     }
    } else if (patchedMatches.Count > 0) {
     patchedSiteHits++;
    }
   }

   if (unpatchedSiteHits > 0 && patchedSiteHits > 0) {
    return new RuleEvaluation(rule, false, false, true, PatcherCodes.PartialPatchDetected,
     L.T("Файл пропатчен частично; требуется восстановление или перепроверка."),
     ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
   }

   if (unpatchedSiteHits == 0 && patchedSiteHits == applicableSites.Count) {
    return new RuleEvaluation(rule, true, true, false, PatcherCodes.AlreadyPatched,
     L.T("Региональное ограничение снято."),
     ImmutableArray<PatchEditAction>.Empty, data, ImmutableArray<PatchDiffHunk>.Empty);
   }

   if (unpatchedSiteHits == 0 && patchedSiteHits > 0) {
    return new RuleEvaluation(rule, false, false, true, PatcherCodes.PartialPatchDetected,
     L.T("Файл пропатчен частично; требуется восстановление или перепроверка."),
     ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
   }

   if (unpatchedSiteHits != applicableSites.Count) {
    return new RuleEvaluation(rule, false, false, false, PatcherCodes.NoVerifiedRuleForBuild,
     PatcherMessages.NoVerifiedRuleMessage,
     ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
   }

   edits.Sort((a, b) => a.Offset.CompareTo(b.Offset));
   for (int i = 1; i < edits.Count; i++) {
    if (edits[i - 1].Offset + edits[i - 1].OriginalBytes.Length > edits[i].Offset) {
     return new RuleEvaluation(rule, false, false, false, PatcherCodes.AmbiguousMatch,
      L.T("Пересекающиеся смещения патча отклонены."),
      ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
    }
   }

   byte[] predicted = null;
   if (computePredictedBytes) {
    predicted = (byte[])data.Clone();
    foreach (var edit in edits) {
     if (edit.Offset < 0 || edit.Offset + edit.ReplacementBytes.Length > predicted.Length) {
      return new RuleEvaluation(rule, false, false, false, PatcherCodes.InvalidRule,
       L.T("Смещение патча выходит за пределы файла."),
       ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
     }
     for (int i = 0; i < edit.OriginalBytes.Length; i++) {
      if (predicted[edit.Offset + i] != edit.OriginalBytes[i]) {
       return new RuleEvaluation(rule, false, false, false, PatcherCodes.TargetChangedSinceScan,
        L.T("Байты файла не совпадают с ожидаемым образцом."),
        ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
      }
     }
     Buffer.BlockCopy(edit.ReplacementBytes, 0, predicted, edit.Offset, edit.ReplacementBytes.Length);
    }
   } else {
    foreach (var edit in edits) {
     if (edit.Offset < 0 || edit.Offset + edit.ReplacementBytes.Length > data.Length) {
      return new RuleEvaluation(rule, false, false, false, PatcherCodes.InvalidRule,
       L.T("Смещение патча выходит за пределы файла."),
       ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
     }
    }
   }

   return new RuleEvaluation(
    rule,
    Compatible: true,
    IsAlreadyPatched: false,
    IsPartial: false,
    ReasonCode: PatcherCodes.DryRunReady,
    Note: L.T("Обход региональных ограничений готов к применению."),
    Edits: edits.ToImmutableArray(),
    PredictedBytes: predicted,
    Hunks: hunks.ToImmutableArray()
   );
  }

  static RuleEvaluation EvaluateText(PatchRule rule, byte[] data, bool computePredictedBytes) {
   bool hasBom = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;
   var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom, throwOnInvalidBytes: true);
   string text;
   try {
    int start = hasBom ? 3 : 0;
    text = utf8Strict.GetString(data, start, data.Length - start);
   } catch (DecoderFallbackException) {
    return new RuleEvaluation(rule, false, false, false, PatcherCodes.ReadFailed,
     L.T("Текстовый файл не является корректным UTF-8."),
     ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
   }

   var textEdits = new List<(string SiteId, int CharOffset, string Search, string Replace)>();
   int patchedCount = 0;
   int unpatchedCount = 0;

   foreach (var tr in rule.TextReplacements) {
    var searchHits = new List<(int Index, int Length, string MatchedText, string ReplacementText)>();
    if (tr.IsRegex) {
     try {
      var regex = new Regex(tr.SearchText, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(4));
      foreach (Match m in regex.Matches(text)) {
       if (m.Success && m.Length > 0) {
        searchHits.Add((m.Index, m.Length, m.Value, m.Result(tr.ReplaceText)));
       }
      }
     } catch (RegexMatchTimeoutException) {
      return new RuleEvaluation(rule, false, false, false, PatcherCodes.ReadFailed,
       L.T("Превышено время анализа текстового файла (regex timeout)."),
       ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
     }
    } else {
     foreach (int pos in FindStringPositions(text, tr.SearchText)) {
      searchHits.Add((pos, tr.SearchText.Length, tr.SearchText, tr.ReplaceText));
     }
    }

    string patchedNeedle = string.IsNullOrEmpty(tr.PatchedMarker) ? tr.ReplaceText : tr.PatchedMarker;
    var replacePositions = FindStringPositions(text, patchedNeedle)
     .Where(rp => !searchHits.Any(sp => rp >= sp.Index && rp < sp.Index + sp.Length))
     .ToList();

    if (!tr.AllowMultiple && (searchHits.Count > 1 || replacePositions.Count > 1)) {
     return new RuleEvaluation(rule, false, false, false, PatcherCodes.AmbiguousMatch,
      L.F("Фрагмент {0} встречается несколько раз.", tr.SiteId),
      ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
    }

    if (searchHits.Count > 0 && replacePositions.Count > 0) {
     return new RuleEvaluation(rule, false, false, true, PatcherCodes.PartialPatchDetected,
      L.F("Обнаружен частичный текстовый патч на участке {0}.", tr.SiteId),
      ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
    }

    if (searchHits.Count > 0) {
     unpatchedCount++;
     foreach (var hit in searchHits) {
      textEdits.Add((tr.SiteId, hit.Index, hit.MatchedText, hit.ReplacementText));
     }
    } else if (replacePositions.Count > 0) {
     patchedCount++;
    }
   }

   if (unpatchedCount > 0 && patchedCount > 0) {
    return new RuleEvaluation(rule, false, false, true, PatcherCodes.PartialPatchDetected,
     L.T("Текстовый файл пропатчен частично."),
     ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
   }

   if (unpatchedCount == 0 && patchedCount == rule.TextReplacements.Length) {
    return new RuleEvaluation(rule, true, true, false, PatcherCodes.AlreadyPatched,
     L.T("Региональное ограничение снято."),
     ImmutableArray<PatchEditAction>.Empty, data, ImmutableArray<PatchDiffHunk>.Empty);
   }

   if (unpatchedCount != rule.TextReplacements.Length) {
    return new RuleEvaluation(rule, false, false, false, PatcherCodes.NoVerifiedRuleForBuild,
     PatcherMessages.NoVerifiedRuleMessage,
     ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
   }

   textEdits.Sort((a, b) => a.CharOffset.CompareTo(b.CharOffset));
   for (int i = 1; i < textEdits.Count; i++) {
    if (textEdits[i - 1].CharOffset + textEdits[i - 1].Search.Length > textEdits[i].CharOffset) {
     return new RuleEvaluation(rule, false, false, false, PatcherCodes.AmbiguousMatch,
      L.T("Пересекающиеся текстовые замены отклонены."),
      ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
    }
   }

   var sb = new StringBuilder(text.Length);
   var hunks = new List<PatchDiffHunk>();
   int cursor = 0;
   foreach (var edit in textEdits) {
    sb.Append(text, cursor, edit.CharOffset - cursor);
    sb.Append(edit.Replace);
    long byteOffset = (hasBom ? 3 : 0) + Encoding.UTF8.GetByteCount(text, 0, edit.CharOffset);
    int byteLen = Encoding.UTF8.GetByteCount(edit.Search);
    hunks.Add(new PatchDiffHunk(edit.SiteId, byteOffset, byteLen, TruncatePreview(edit.Search), TruncatePreview(edit.Replace)));
    cursor = edit.CharOffset + edit.Search.Length;
   }
   sb.Append(text, cursor, text.Length - cursor);

   byte[] bodyBytes = new UTF8Encoding(false).GetBytes(sb.ToString());
   byte[] predicted;
   if (hasBom) {
    predicted = new byte[3 + bodyBytes.Length];
    predicted[0] = 0xEF; predicted[1] = 0xBB; predicted[2] = 0xBF;
    Buffer.BlockCopy(bodyBytes, 0, predicted, 3, bodyBytes.Length);
   } else {
    predicted = bodyBytes;
   }

   return new RuleEvaluation(
    rule,
    Compatible: true,
    IsAlreadyPatched: false,
    IsPartial: false,
    ReasonCode: PatcherCodes.DryRunReady,
    Note: L.T("Обход региональных ограничений готов к применению."),
    Edits: ImmutableArray<PatchEditAction>.Empty,
    PredictedBytes: predicted,
    Hunks: hunks.ToImmutableArray()
   );
  }

  static bool IsRootKey(string siteId) => siteId != null && siteId.Length > 1 && siteId[0] == '/';

  static RuleEvaluation EvaluateJsonEnvMerge(PatchRule rule, byte[] targetBytes, bool computePredictedBytes) {
   string originalText = Encoding.UTF8.GetString(targetBytes ?? Array.Empty<byte>()).TrimStart('\uFEFF');
   System.Text.Json.Nodes.JsonObject rootObj;
   try {
    var parsed = string.IsNullOrWhiteSpace(originalText)
     ? new System.Text.Json.Nodes.JsonObject()
     : System.Text.Json.Nodes.JsonNode.Parse(originalText, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
    rootObj = parsed as System.Text.Json.Nodes.JsonObject;
    if (rootObj == null) {
     return new RuleEvaluation(rule, false, false, false, PatcherCodes.NoVerifiedRuleForBuild, L.T("Ожидался JSON-объект конфигурации."), ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
    }
   } catch (Exception ex) {
    return new RuleEvaluation(rule, false, false, false, PatcherCodes.NoVerifiedRuleForBuild, L.F("Ошибка разбора JSON: {0}", ex.Message), ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
   }

   var envObj = rootObj["env"] as System.Text.Json.Nodes.JsonObject;
   if (envObj == null && rootObj["env"] != null) {
    return new RuleEvaluation(rule, false, false, false, PatcherCodes.NoVerifiedRuleForBuild, L.T("Поле env в JSON не является объектом."), ImmutableArray<PatchEditAction>.Empty, null, ImmutableArray<PatchDiffHunk>.Empty);
   }

   int alreadySet = 0;
   var missing = new List<PatchTextReplacement>();
   foreach (var kv in rule.TextReplacements) {
    string curVal = IsRootKey(kv.SiteId) ? rootObj[kv.SiteId.Substring(1)]?.ToJsonString().Trim('"') : envObj?[kv.SiteId]?.ToString();
    if (string.Equals(curVal, kv.ReplaceText, StringComparison.Ordinal)) alreadySet++;
    else missing.Add(kv);
   }

   if (missing.Count == 0) {
    return new RuleEvaluation(rule, true, true, false, PatcherCodes.AlreadyPatched, L.T("Параметры приватности и отключения телеметрии уже применены."), ImmutableArray<PatchEditAction>.Empty, computePredictedBytes ? targetBytes : null, ImmutableArray<PatchDiffHunk>.Empty);
   }

   foreach (var kv in missing) {
    if (IsRootKey(kv.SiteId)) {
     string key = kv.SiteId.Substring(1);
     rootObj[key] = kv.ReplaceText == "true" ? System.Text.Json.Nodes.JsonValue.Create(true)
      : kv.ReplaceText == "false" ? System.Text.Json.Nodes.JsonValue.Create(false)
      : System.Text.Json.Nodes.JsonValue.Create(kv.ReplaceText);
     continue;
    }
    if (envObj == null) {
     envObj = new System.Text.Json.Nodes.JsonObject();
     rootObj["env"] = envObj;
    }
    envObj[kv.SiteId] = kv.ReplaceText;
   }

   string updatedJson = rootObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
   byte[] predicted = computePredictedBytes ? new UTF8Encoding(false).GetBytes(updatedJson) : null;
   var hunks = missing.Select(kv => new PatchDiffHunk(
    kv.SiteId,
    0,
    0,
    "(unset)",
    IsRootKey(kv.SiteId) ? $"{kv.SiteId.Substring(1)} = {kv.ReplaceText}" : $"env.{kv.SiteId} = \"{kv.ReplaceText}\""
   )).ToImmutableArray();

   return new RuleEvaluation(
    rule,
    Compatible: true,
    IsAlreadyPatched: false,
    IsPartial: alreadySet > 0,
    ReasonCode: PatcherCodes.DryRunReady,
    Note: L.T("Конфигурация готова к обновлению (добавление env-флагов приватности)."),
    Edits: ImmutableArray<PatchEditAction>.Empty,
    PredictedBytes: predicted,
    Hunks: hunks
   );
  }

  static List<int> FindMaskMatches(byte[] data, byte?[] mask, int patchOffset, byte?[] expectedSliceMask) {
   var hits = new List<int>();
   int len = mask.Length;
   if (data.Length < len) return hits;

   // Locate longest contiguous fixed byte run in mask to accelerate large binary scans via Span.IndexOf.
   int bestStart = 0, bestLen = 0, curStart = -1;
   for (int j = 0; j < len; j++) {
    if (mask[j].HasValue) {
     if (curStart < 0) curStart = j;
     int curLen = j - curStart + 1;
     if (curLen > bestLen) { bestStart = curStart; bestLen = curLen; }
    } else {
     curStart = -1;
    }
   }

   if (bestLen <= 0) return hits;
   byte[] anchor = new byte[bestLen];
   for (int j = 0; j < bestLen; j++) anchor[j] = mask[bestStart + j].Value;

   ReadOnlySpan<byte> dataSpan = data;
   ReadOnlySpan<byte> anchorSpan = anchor;
   int searchPos = bestStart;
   int maxAnchorStart = data.Length - len + bestStart;

   while (searchPos <= maxAnchorStart) {
    int rel = dataSpan.Slice(searchPos, maxAnchorStart - searchPos + bestLen).IndexOf(anchorSpan);
    if (rel < 0) break;
    int anchorPos = searchPos + rel;
    int candStart = anchorPos - bestStart;

    bool match = true;
    for (int j = 0; j < len; j++) {
     if (mask[j].HasValue && data[candStart + j] != mask[j].Value) {
      match = false;
      break;
     }
    }
    if (match) {
     for (int k = 0; k < expectedSliceMask.Length; k++) {
      if (expectedSliceMask[k].HasValue && data[candStart + patchOffset + k] != expectedSliceMask[k].Value) {
       match = false;
       break;
      }
     }
    }
    if (match) hits.Add(candStart);
    searchPos = anchorPos + 1;
   }
   return hits;
  }

  static List<int> FindStringPositions(string text, string needle) {
   var hits = new List<int>();
   int idx = 0;
   while (idx <= text.Length - needle.Length) {
    int found = text.IndexOf(needle, idx, StringComparison.Ordinal);
    if (found < 0) break;
    hits.Add(found);
    idx = found + needle.Length;
   }
   return hits;
  }

  static string FormatHexPreview(byte[] bytes) {
   if (bytes.Length <= 16) return BitConverter.ToString(bytes).Replace('-', ' ');
   return BitConverter.ToString(bytes, 0, 16).Replace('-', ' ') + " ...";
  }

  static string TruncatePreview(string text) {
   if (string.IsNullOrEmpty(text)) return "";
   return text.Length <= 80 ? text : text.Substring(0, 77) + "...";
  }
 }

 public static class PatchScanner {
  static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Path, string Sha)> vaultMatchCache = new(StringComparer.OrdinalIgnoreCase);
  // Find a verified original in the vault whose patched form is exactly the current file (same size, rule output SHA-256 equal).
  // Lets AI DNS restore any build it ever patched, even when the journal entry was replaced by a later version.
  internal static (string Path, string Sha, byte[] Bytes) FindVaultOriginal(PatchJournal journal, PatchRuleCatalog catalog, PatchTargetId targetId, long currentSize, string currentSha, bool loadBytes = false) {
   try {
    string dir = journal.BackupsDirectory;
    if (!Directory.Exists(dir)) return (null, null, null);
    if (vaultMatchCache.TryGetValue(currentSha, out var hit)) {
     if (hit.Path == null || !File.Exists(hit.Path)) return (null, null, null);
     return (hit.Path, hit.Sha, loadBytes ? journal.ReadVerifiedBackup(hit.Sha) : null);
    }
    var rules = catalog.ForTarget(targetId).ToList();
    foreach (var f in Directory.EnumerateFiles(dir, "*.bin")) {
     var fi = new FileInfo(f);
     if (fi.Length != currentSize) continue;
     string sha = Path.GetFileNameWithoutExtension(f);
     byte[] b;
     try { b = journal.ReadVerifiedBackup(sha); } catch { continue; }
     foreach (var r in rules) {
      var ev = PatchRuleEvaluator.EvaluateBytesOnly(r, b);
      if (ev.PredictedBytes != null && string.Equals(PatcherNativeIo.Sha256Hex(ev.PredictedBytes), currentSha, StringComparison.OrdinalIgnoreCase)) {
       vaultMatchCache[currentSha] = (f, sha);
       return (f, sha, loadBytes ? b : null);
      }
     }
    }
    vaultMatchCache[currentSha] = (null, null);
   } catch { }
   return (null, null, null);
  }
  public static string TryReadAsarVersion(string asarPath) => AsarReader.TryReadPackageVersion(asarPath);

  public static ImmutableArray<PatchTargetStatus> Scan(PatchScanOptions options = null) {
   options ??= new PatchScanOptions();
   var builder = ImmutableArray.CreateBuilder<PatchTargetStatus>(PatchTargetCatalog.All.Length);
   foreach (var desc in PatchTargetCatalog.All) {
    builder.Add(ScanTarget(desc.Id, options));
   }
   return builder.ToImmutable();
  }

  public static PatchTargetStatus ScanTarget(PatchTargetId targetId, PatchScanOptions options = null) {
   options ??= new PatchScanOptions();
   var desc = PatchTargetCatalog.Get(targetId);
   var catalog = options.Catalog ?? PatchRuleCatalog.BuiltIn;
   var discovered = DiscoverTarget(targetId, options);
   string effectiveVault = PatchJournal.ResolveEffectiveVaultRoot(options.VaultRoot, discovered.Path);
   var journal = new PatchJournal(effectiveVault);

   // Check patcher-specific pending elevation latch first (scoped to this target when recorded).
   var pendingState = PatcherPendingLatch.Inspect(options.PendingRoot, options.ReceiptRoot ?? journal.ReceiptsDirectory, targetId: targetId);

   if (discovered.ReparseErrorPath != null) {
    return new PatchTargetStatus(
     targetId, desc.DisplayName, PatchState.IncompatibleVersion, PatcherMessages.StateLabel(PatchState.IncompatibleVersion),
     null, null, null, null, 0, false, false, false, null,
     PatcherCodes.SymlinkOrReparseRejected,
     L.F("Обнаружена небезопасная символическая ссылка или точка повторной обработки: {0}", discovered.ReparseErrorPath),
     PatcherMessages.ServerLimitationNote,
     ImmutableArray<PatchRuleSummary>.Empty,
     AdditionalPaths: discovered.AdditionalPaths,
     IsCustomPath: discovered.IsCustomPath
    );
   }

   if (discovered.Path == null) {
    var rules = catalog.ForTarget(targetId).Select(r => new PatchRuleSummary(r.Id, r.DisplayName, r.Description, false, PatcherMessages.StateLabel(PatchState.NotInstalled))).ToImmutableArray();
    string msg = discovered.MissingCustomPath != null
     ? L.F("Выбранный вручную файл не найден: {0}", discovered.MissingCustomPath)
     : L.F("{0} не найден в разрешённых папках установки.", desc.DisplayName);
    return new PatchTargetStatus(
     targetId, desc.DisplayName, PatchState.NotInstalled, PatcherMessages.StateLabel(PatchState.NotInstalled),
     discovered.MissingCustomPath, null, null, null, 0, false, false, false, null,
     PatcherCodes.NotInstalled,
     msg,
     PatcherMessages.ServerLimitationNote,
     rules,
     AdditionalPaths: discovered.AdditionalPaths,
     IsCustomPath: discovered.IsCustomPath
    );
   }

   byte[] targetBytes;
   string currentSha;
   try {
    targetBytes = PatcherNativeIo.ReadAllBytesSafe(discovered.Path, out currentSha);
   } catch (PatcherException ex) when (ex.Code == PatcherCodes.SymlinkOrReparseRejected) {
    return new PatchTargetStatus(
     targetId, desc.DisplayName, PatchState.IncompatibleVersion, PatcherMessages.StateLabel(PatchState.IncompatibleVersion),
     null, discovered.Version, discovered.VersionSource, null, 0, false, false, false, null,
     PatcherCodes.SymlinkOrReparseRejected,
     L.F("Отклонён небезопасный файл (reparse point): {0}", discovered.Path),
     PatcherMessages.ServerLimitationNote,
     ImmutableArray<PatchRuleSummary>.Empty,
     AdditionalPaths: discovered.AdditionalPaths,
     IsCustomPath: discovered.IsCustomPath
    );
   } catch (Exception ex) {
    return new PatchTargetStatus(
     targetId, desc.DisplayName, PatchState.RecoveryNeeded, PatcherMessages.StateLabel(PatchState.RecoveryNeeded),
     discovered.Path, discovered.Version, discovered.VersionSource, null, 0, false, false, false, null,
     ex is PatcherException pe ? pe.Code : PatcherCodes.ReadFailed,
     ex.Message,
     PatcherMessages.ServerLimitationNote,
     ImmutableArray<PatchRuleSummary>.Empty,
     AdditionalPaths: discovered.AdditionalPaths,
     IsCustomPath: discovered.IsCustomPath
    );
   }

   bool writable = PatcherNativeIo.CurrentUserCanWritePath(discovered.Path);
   bool needsElevation = !writable;
   string targetArch = desc.IsElectronJs ? "JS" : (PatchRuleEvaluator.DetectPeArchitecture(targetBytes) ?? "unknown");

   PatchJournalEntry entry = null;
   bool journalCorrupt = false;
   try {
    entry = journal.FindEntryReadOnly(discovered.Path);
   } catch {
    journalCorrupt = true;
   }

   bool hasBackup = entry != null && journal.HasVerifiedBackup(entry.OrigHash);
   string vaultBackupSha = hasBackup ? entry.OrigHash : null;

   // Evaluate all rules for this target without allocating full predicted output buffers during scan.
   var evaluations = catalog.ForTarget(targetId)
    .Select(r => PatchRuleEvaluator.Evaluate(r, targetBytes, discovered.Version, computePredictedBytes: false))
    .ToList();
   bool anySigMatched = evaluations.Any(e => e.SignatureMatched);

   var summaries = evaluations.Select(ev => new PatchRuleSummary(
    ev.Rule.Id,
    ev.Rule.DisplayName,
    ev.Rule.Description,
    ev.Compatible && !ev.IsPartial,
    ev.Note ?? ""
   )).ToImmutableArray();

   var (sigState, sigDetail) = desc.IsElectronJs
    ? (PatchSignatureState.NotApplicable, null)
    : InspectAuthenticode(discovered.Path);

   // Unresolved patcher UAC latch or interrupted Applying/Restoring phase demands recovery first.
   if (pendingState == PatcherPendingLatch.LatchState.Unresolved || journalCorrupt ||
       (entry != null && (entry.Phase == "Applying" || entry.Phase == "Restoring" || entry.Phase == "Failed"))) {
    return new PatchTargetStatus(
     targetId, desc.DisplayName, PatchState.RecoveryNeeded, PatcherMessages.StateLabel(PatchState.RecoveryNeeded),
     discovered.Path, discovered.Version, discovered.VersionSource, currentSha, targetBytes.LongLength,
     writable, needsElevation, hasBackup, entry?.RuleId,
     pendingState == PatcherPendingLatch.LatchState.Unresolved ? PatcherCodes.PendingOperationUnresolved : (entry?.LastErrorCode ?? PatcherCodes.VaultCasMismatch),
     L.T("Прошлая операция патчера не завершена; используйте восстановление."),
     PatcherMessages.ServerLimitationNote,
     summaries, sigState, sigDetail, discovered.AdditionalPaths,
     targetArch, anySigMatched, PatchExternalBackupState.None, null, vaultBackupSha, discovered.IsCustomPath
    );
   }

   // Any rule showing partial patch indicates interrupted or drifted state.
   var partial = evaluations.FirstOrDefault(e => e.IsPartial);
   if (partial != null) {
    return new PatchTargetStatus(
     targetId, desc.DisplayName, PatchState.StaleAfterUpdate, PatcherMessages.StateLabel(PatchState.StaleAfterUpdate),
     discovered.Path, discovered.Version, discovered.VersionSource, currentSha, targetBytes.LongLength,
     writable, needsElevation, hasBackup, entry?.RuleId ?? partial.Rule.Id,
     partial.ReasonCode,
     partial.Note,
     PatcherMessages.ServerLimitationNote,
     summaries, sigState, sigDetail, discovered.AdditionalPaths,
     targetArch, true, PatchExternalBackupState.None, null, vaultBackupSha, discovered.IsCustomPath
    );
   }

   bool updatedSinceLastPatch = false;
   // Journal-recorded Patched state check (detects auto-update drift!).
   if (entry != null && entry.Phase == "Patched") {
    if (!string.Equals(currentSha, entry.PatchedHash, StringComparison.OrdinalIgnoreCase)) {
     if (!string.Equals(currentSha, entry.OrigHash, StringComparison.OrdinalIgnoreCase)) {
      bool cleanUpdatedBuild = evaluations.Any(e => e.Compatible && !e.IsAlreadyPatched && !e.IsPartial);
      if (cleanUpdatedBuild) {
       // App auto-updated cleanly to a new compatible unpatched build; allow fresh backup & patch.
       updatedSinceLastPatch = true;
       hasBackup = false;
       vaultBackupSha = null;
      } else if (evaluations.Any(e => e.IsAlreadyPatched) && FindVaultOriginal(journal, catalog, targetId, targetBytes.LongLength, currentSha).Path != null) {
       // a different build that AI DNS patched earlier: fall through to the patched-build branch, which offers restore from the vault
       hasBackup = false;
      } else {
       return new PatchTargetStatus(
        targetId, desc.DisplayName, PatchState.StaleAfterUpdate, PatcherMessages.StateLabel(PatchState.StaleAfterUpdate),
        discovered.Path, discovered.Version, discovered.VersionSource, currentSha, targetBytes.LongLength,
        writable, needsElevation, hasBackup, entry.RuleId,
        PatcherCodes.StaleAfterUpdate,
        L.T("Файл изменился после установки патча (вероятно, после обновления приложения). Откат заблокирован во избежание повреждения новой сборки."),
        PatcherMessages.ServerLimitationNote,
        summaries, sigState, sigDetail, discovered.AdditionalPaths,
        targetArch, anySigMatched, PatchExternalBackupState.None, null, vaultBackupSha, discovered.IsCustomPath, true
       );
      }
     }
    } else {
     var (extStateP, extPathP, _) = InspectExternalBackup(targetId, discovered.Path, currentSha, PatchState.Patched, catalog);
     string patchedMsg = hasBackup
      ? L.T("Подтверждённый патч применён и проверен по SHA-256.")
      : L.T("Патч применён, но резервная копия в хранилище AGDNS отсутствует — откат недоступен.");
     return new PatchTargetStatus(
      targetId, desc.DisplayName, PatchState.Patched, PatcherMessages.StateLabel(PatchState.Patched),
      discovered.Path, discovered.Version, discovered.VersionSource, currentSha, targetBytes.LongLength,
      writable, needsElevation, hasBackup, entry.RuleId,
      PatcherCodes.AlreadyPatched,
      patchedMsg,
      PatcherMessages.ServerLimitationNote,
      summaries, sigState, sigDetail, discovered.AdditionalPaths,
      targetArch, true, extStateP, extPathP, vaultBackupSha, discovered.IsCustomPath
     );
    }
   }

   var alreadyPatchedRule = evaluations.FirstOrDefault(e => e.IsAlreadyPatched);
   if (alreadyPatchedRule != null) {
    var (extState, extPath, _) = InspectExternalBackup(targetId, discovered.Path, currentSha, PatchState.ExternalPatch, catalog);
    if (extState != PatchExternalBackupState.VerifiedOriginal) {
     // A vault backup from an earlier AI DNS patch of this exact build (journal entry lost or replaced): restorable too.
     var vm = FindVaultOriginal(journal, catalog, targetId, targetBytes.LongLength, currentSha);
     if (vm.Path != null) { extState = PatchExternalBackupState.VerifiedOriginal; extPath = vm.Path; }
    }
    string extMsg = extState == PatchExternalBackupState.VerifiedOriginal
     ? L.T("Байты обхода региона уже присутствуют в файле (применены вне AGDNS). Найдена проверенная внешняя резервная копия — доступен откат.")
     : extState == PatchExternalBackupState.StaleOrMismatched
      ? L.T("Байты обхода региона уже присутствуют в файле (применены вне AGDNS). Внешняя резервная копия рядом с файлом устарела или не совпадает — откат недоступен.")
      : L.T("Байты обхода региона уже присутствуют в файле (применены вне AGDNS). Оригинальная резервная копия отсутствует — откат недоступен.");
    return new PatchTargetStatus(
     targetId, desc.DisplayName, PatchState.ExternalPatch, PatcherMessages.StateLabel(PatchState.ExternalPatch),
     discovered.Path, discovered.Version, discovered.VersionSource, currentSha, targetBytes.LongLength,
     writable, needsElevation, false, alreadyPatchedRule.Rule.Id,
     PatcherCodes.ExternalPatchDetected,
     extMsg,
     PatcherMessages.ServerLimitationNote,
     summaries, sigState, sigDetail, discovered.AdditionalPaths,
     targetArch, true, extState, extPath, null, discovered.IsCustomPath
    );
   }

   var applicableRule = evaluations.FirstOrDefault(e => e.Compatible && !e.IsAlreadyPatched);
   if (applicableRule != null) {
    var (extStateU, extPathU, _) = InspectExternalBackup(targetId, discovered.Path, currentSha, PatchState.Unpatched, catalog);
    string unpatchedMsg = updatedSinceLastPatch
     ? L.T("Приложение обновилось с момента прошлого патча; найдено совместимое правило для новой версии.")
     : L.T("Найдено совместимое правило; перед применением проверьте анализ (Dry-Run).");
    return new PatchTargetStatus(
     targetId, desc.DisplayName, PatchState.Unpatched, PatcherMessages.StateLabel(PatchState.Unpatched),
     discovered.Path, discovered.Version, discovered.VersionSource, currentSha, targetBytes.LongLength,
     writable, needsElevation, hasBackup, null,
     PatcherCodes.DryRunReady,
     unpatchedMsg,
     PatcherMessages.ServerLimitationNote,
     summaries, sigState, sigDetail, discovered.AdditionalPaths,
     targetArch, true, extStateU, extPathU, vaultBackupSha, discovered.IsCustomPath, updatedSinceLastPatch
    );
   }

   // Fail closed honestly if no verified clean-room rule matches this build.
   var firstNonVersion = evaluations.FirstOrDefault(e => e.ReasonCode != PatcherCodes.VersionMismatch && e.ReasonCode != PatcherCodes.UnknownVersion);
   bool missingVersionOnly = string.IsNullOrWhiteSpace(discovered.Version) && firstNonVersion == null && evaluations.Count > 0;
   string reasonCode = missingVersionOnly
    ? (anySigMatched ? PatcherCodes.UnknownVersion : PatcherCodes.NoVerifiedRuleForBuild)
    : (firstNonVersion?.ReasonCode ?? evaluations.FirstOrDefault()?.ReasonCode ?? PatcherCodes.NoVerifiedRuleForBuild);
   string reasonMsg = missingVersionOnly
    ? (anySigMatched ? (evaluations.FirstOrDefault()?.Note ?? PatcherMessages.NoVerifiedRuleMessage) : PatcherMessages.NoVerifiedRuleMessage)
    : (firstNonVersion?.Note ?? evaluations.FirstOrDefault()?.Note ?? PatcherMessages.NoVerifiedRuleMessage);
   var (extStateInc, extPathInc, _) = InspectExternalBackup(targetId, discovered.Path, currentSha, PatchState.IncompatibleVersion, catalog);
   return new PatchTargetStatus(
    targetId, desc.DisplayName, PatchState.IncompatibleVersion, PatcherMessages.StateLabel(PatchState.IncompatibleVersion),
    discovered.Path, discovered.Version, discovered.VersionSource, currentSha, targetBytes.LongLength,
    writable, needsElevation, hasBackup, null,
    reasonCode,
    reasonMsg,
    PatcherMessages.ServerLimitationNote,
    summaries, sigState, sigDetail, discovered.AdditionalPaths,
    targetArch, anySigMatched, extStateInc, extPathInc, vaultBackupSha, discovered.IsCustomPath
   );
  }

  internal static (PatchExternalBackupState State, string Path, byte[] VerifiedBytes) InspectExternalBackup(
   PatchTargetId targetId,
   string targetPath,
   string currentSha,
   PatchState currentState,
   PatchRuleCatalog catalog
  ) {
   if (string.IsNullOrWhiteSpace(targetPath)) return (PatchExternalBackupState.None, null, null);
   string[] suffixes = PatchTargetCatalog.Get(targetId).IsElectronJs
    ? new[] { ".bak", ".ag_backup", ".agybak" }
    : new[] { ".agybak", ".bak" };

   PatchExternalBackupState bestState = PatchExternalBackupState.None;
   string bestPath = null;
   int bestRank = 0;

   void ConsiderFallback(PatchExternalBackupState st, string path, int rank) {
    if (rank > bestRank) {
     bestRank = rank;
     bestState = st;
     bestPath = path;
    }
   }

   foreach (string suffix in suffixes) {
    string cand = targetPath + suffix;
    if (!PathSegmentExistsOrReparse(cand, out bool hadReparse, out _)) {
     if (hadReparse) ConsiderFallback(PatchExternalBackupState.ReparseRejected, cand, 4);
     continue;
    }
    try {
     byte[] bakBytes = PatcherNativeIo.ReadAllBytesSafe(cand, out string bakSha);
     if (bakBytes.Length == 0) {
      ConsiderFallback(PatchExternalBackupState.StaleOrMismatched, cand, 2);
      continue;
     }
     var evals = catalog.ForTarget(targetId).Select(r => PatchRuleEvaluator.EvaluateBytesOnly(r, bakBytes)).ToList();
     if (currentState == PatchState.ExternalPatch || currentState == PatchState.Patched) {
      if (evals.Any(ev => ev.Compatible && !ev.IsAlreadyPatched && ev.PredictedBytes != null &&
                          string.Equals(PatcherNativeIo.Sha256Hex(ev.PredictedBytes), currentSha, StringComparison.OrdinalIgnoreCase))) {
       return (PatchExternalBackupState.VerifiedOriginal, cand, bakBytes);
      }
      if (evals.Any(ev => ev.IsAlreadyPatched)) {
       ConsiderFallback(PatchExternalBackupState.AlreadyPatched, cand, 3);
       continue;
      }
      ConsiderFallback(PatchExternalBackupState.StaleOrMismatched, cand, 2);
      continue;
     }
     if (string.Equals(bakSha, currentSha, StringComparison.OrdinalIgnoreCase)) {
      return (PatchExternalBackupState.VerifiedOriginal, cand, null);
     }
     if (evals.Any(ev => ev.IsAlreadyPatched)) {
      ConsiderFallback(PatchExternalBackupState.AlreadyPatched, cand, 3);
      continue;
     }
     ConsiderFallback(PatchExternalBackupState.StaleOrMismatched, cand, 2);
    } catch (PatcherException ex) when (ex.Code == PatcherCodes.SymlinkOrReparseRejected) {
     ConsiderFallback(PatchExternalBackupState.ReparseRejected, cand, 4);
    } catch {
     ConsiderFallback(PatchExternalBackupState.Unreadable, cand, 1);
    }
   }
   return (bestState, bestPath, null);
  }

  public static bool ResolveUserTargetPath(PatchTargetId targetId, string rawInput, out string resolvedPath, out string error) {
   resolvedPath = null;
   error = null;
   string cleaned = (rawInput ?? "").Trim().Trim('"', '\'');
   if (string.IsNullOrWhiteSpace(cleaned) || !Path.IsPathFullyQualified(cleaned)) {
    error = L.T("Укажите полный путь к файлу или папке приложения.");
    return false;
   }
   string full;
   try {
    full = Path.GetFullPath(cleaned);
   } catch (Exception ex) {
    error = ex.Message;
    return false;
   }

   try {
    PatcherNativeIo.VerifyNoReparseInPath(full, allowMissingTail: false);
   } catch (PatcherException ex) when (ex.Code == PatcherCodes.SymlinkOrReparseRejected) {
    error = L.F("Отклонён небезопасный путь (reparse point): {0}", full);
    return false;
   } catch (FileNotFoundException) {
    error = L.F("Выбранный путь не найден: {0}", full);
    return false;
   } catch (Exception ex) {
    error = ex.Message;
    return false;
   }

   if (File.Exists(full)) {
    if (IsAllowedFilename(targetId, full)) {
     resolvedPath = full;
     return true;
    }
    // Convenience: if the user selected the main Electron launcher (Antigravity.exe / Antigravity IDE.exe),
    // try resolving the real target binary/script inside its installation directory.
    string leaf = Path.GetFileName(full);
    if ((targetId == PatchTargetId.Antigravity || targetId == PatchTargetId.AntigravityIde) &&
        (string.Equals(leaf, "Antigravity.exe", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(leaf, "Antigravity IDE.exe", StringComparison.OrdinalIgnoreCase))) {
     string parentDir = Path.GetDirectoryName(full);
     if (!string.IsNullOrEmpty(parentDir) && TryResolveFromInstallDirectory(targetId, parentDir, out resolvedPath, out error)) {
      return true;
     }
     if (!string.IsNullOrEmpty(error)) return false;
    }
    string expected = Path.GetFileName(PatchTargetCatalog.Get(targetId).RelativeBinaryHint);
    error = L.F("Ожидается файл {0}.", expected);
    return false;
   }

   if (Directory.Exists(full)) {
    if (TryResolveFromInstallDirectory(targetId, full, out resolvedPath, out error)) {
     return true;
    }
    if (!string.IsNullOrEmpty(error)) return false;
    string expected = Path.GetFileName(PatchTargetCatalog.Get(targetId).RelativeBinaryHint);
    error = L.F("В выбранной папке не найден файл {0}.", expected);
    return false;
   }

   error = L.F("Выбранный путь не найден: {0}", full);
   return false;
  }

  static bool TryResolveFromInstallDirectory(PatchTargetId targetId, string rootDir, out string resolvedPath, out string error) {
   resolvedPath = null;
   error = null;
   string[] rels = targetId switch {
    PatchTargetId.Antigravity => new[] {
     @"resources\bin\language_server.exe",
     @"resources\bin\language_server_windows_x64.exe",
     @"resources\app\extensions\antigravity\bin\language_server_windows_x64.exe",
     "language_server.exe",
     "language_server_windows_x64.exe"
    },
    PatchTargetId.AntigravityIde => new[] {
     @"resources\app\out\main.js",
     @"resources\app\main.js",
     @"out\main.js",
     "main.js"
    },
    PatchTargetId.CliAgy => new[] {
     "agy.exe",
     @"bin\agy.exe",
     @"resources\bin\agy.exe",
     @".gemini\bin\agy.exe"
    },
    _ => Array.Empty<string>()
   };
   foreach (string rel in rels) {
    string cand = Path.GetFullPath(Path.Combine(rootDir, rel));
    if (!IsSubPath(rootDir, cand)) continue;
    if (PathSegmentExistsOrReparse(cand, out bool hadReparse, out _)) {
     resolvedPath = cand;
     return true;
    }
    if (hadReparse) {
     error = L.F("Отклонён небезопасный путь (reparse point): {0}", cand);
     return false;
    }
   }
   return false;
  }

  internal static DiscoveredTarget DiscoverTarget(PatchTargetId targetId, PatchScanOptions options) {
   var candidates = new List<(string FilePath, string AllowRoot, string RegistryVersion)>();

   if (!string.IsNullOrWhiteSpace(options.FixtureRoot)) {
    string fixRoot = Path.GetFullPath(options.FixtureRoot);
    try {
     if (Directory.Exists(fixRoot)) {
      PatcherNativeIo.VerifyNoReparseInPath(fixRoot, allowMissingTail: false);
     }
    } catch (PatcherException ex) when (ex.Code == PatcherCodes.SymlinkOrReparseRejected) {
     return new DiscoveredTarget(targetId, null, null, null, fixRoot);
    }

    foreach (string rel in FixtureRelativeCandidates(targetId)) {
     string full = Path.GetFullPath(Path.Combine(fixRoot, rel));
     if (IsSubPath(fixRoot, full)) {
      candidates.Add((full, fixRoot, null));
     }
    }
   }

   if (options.IncludeHostPaths) {
    AddHostCandidates(targetId, candidates);
   }

   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   var found = new List<(string FilePath, string Version, string VersionSource)>();
   string reparseHit = null;

   foreach (var cand in candidates) {
    string full = Path.GetFullPath(cand.FilePath);
    if (!seen.Add(full)) continue;
    if (!IsAllowedFilename(targetId, full)) continue;

    try {
     // Check reparse status on path segments even if leaf appears dangling or missing.
     if (!PathSegmentExistsOrReparse(full, out bool hadReparse, out string reparseSeg)) {
      if (hadReparse) reparseHit ??= reparseSeg;
      continue;
     }
     PatcherNativeIo.VerifyNoReparseInPath(full, allowMissingTail: false);
     if (!File.Exists(full)) continue;

     var (ver, verSource) = DetectVersion(targetId, full, cand.AllowRoot, cand.RegistryVersion);
     found.Add((full, ver, verSource));
    } catch (PatcherException ex) when (ex.Code == PatcherCodes.SymlinkOrReparseRejected) {
     reparseHit ??= full;
    } catch {
     // Ignore unreadable or transient probe candidates and continue checking allowlist.
    }
   }

   if (found.Count > 0) {
    PatchJournalDocument journalDoc = null;
    try { journalDoc = new PatchJournal(options.VaultRoot).ReadReadOnly(); } catch { }
    PatchJournalDocument userJournalDoc = null;
    if (string.IsNullOrWhiteSpace(options.VaultRoot) && Directory.Exists(PatchJournal.UserVaultRoot)) {
     try { userJournalDoc = new PatchJournal(PatchJournal.UserVaultRoot, enforceProtectedAcl: false).ReadReadOnly(); } catch { }
    }
    string customOverride = options.GetTargetPathOverride(targetId);
    if (!string.IsNullOrWhiteSpace(customOverride)) {
     if (ResolveUserTargetPath(targetId, customOverride, out string customResolved, out _)) {
      string customCanon = Path.GetFullPath(customResolved);
      var matched = found.FirstOrDefault(f => string.Equals(f.FilePath, customCanon, StringComparison.OrdinalIgnoreCase));
      if (matched.FilePath == null) {
       var (cVer, cVerSrc) = DetectVersion(targetId, customCanon, null, null);
       matched = (customCanon, cVer, cVerSrc);
      }
      var customExtras = found.Where(f => !string.Equals(f.FilePath, matched.FilePath, StringComparison.OrdinalIgnoreCase)).Select(f => f.FilePath).ToImmutableArray();
      return new DiscoveredTarget(targetId, matched.FilePath, matched.Version, matched.VersionSource, null, customExtras, IsCustomPath: true);
     }
     // Check if customOverride failed specifically because of a reparse point.
     try {
      string cleanCust = customOverride.Trim().Trim('"', '\'');
      if (Path.IsPathFullyQualified(cleanCust)) PatcherNativeIo.VerifyNoReparseInPath(Path.GetFullPath(cleanCust), allowMissingTail: true);
     } catch (PatcherException ex) when (ex.Code == PatcherCodes.SymlinkOrReparseRejected) {
      return new DiscoveredTarget(targetId, null, null, null, customOverride, found.Select(f => f.FilePath).ToImmutableArray(), IsCustomPath: true);
     }
     return new DiscoveredTarget(targetId, null, null, null, null, found.Select(f => f.FilePath).ToImmutableArray(), IsCustomPath: true, MissingCustomPath: customOverride);
    }

    var primary = found.FirstOrDefault(f =>
     (journalDoc != null && journalDoc.Entries.Any(e => !string.Equals(e.Phase, "Restored", StringComparison.OrdinalIgnoreCase) && string.Equals(e.TargetPath, f.FilePath, StringComparison.OrdinalIgnoreCase))) ||
     (userJournalDoc != null && userJournalDoc.Entries.Any(e => !string.Equals(e.Phase, "Restored", StringComparison.OrdinalIgnoreCase) && string.Equals(e.TargetPath, f.FilePath, StringComparison.OrdinalIgnoreCase))));
    if (primary.FilePath == null) {
     primary = found
      .OrderByDescending(f => !string.IsNullOrWhiteSpace(f.Version))
      .ThenByDescending(f => PatchRuleCatalog.TryParseNormalizedVersion(f.Version, out var parsed) ? parsed : new Version(0, 0, 0, 0))
      .ThenByDescending(f => { try { return File.GetLastWriteTimeUtc(f.FilePath); } catch { return DateTime.MinValue; } })
      .First();
    }
    var extras = found.Where(f => !string.Equals(f.FilePath, primary.FilePath, StringComparison.OrdinalIgnoreCase)).Select(f => f.FilePath).ToImmutableArray();
    return new DiscoveredTarget(targetId, primary.FilePath, primary.Version, primary.VersionSource, null, extras);
   }

   string customOnly = options.GetTargetPathOverride(targetId);
   if (!string.IsNullOrWhiteSpace(customOnly)) {
    if (ResolveUserTargetPath(targetId, customOnly, out string customResolved, out _)) {
     string customCanon = Path.GetFullPath(customResolved);
     var (cVer, cVerSrc) = DetectVersion(targetId, customCanon, null, null);
     return new DiscoveredTarget(targetId, customCanon, cVer, cVerSrc, null, ImmutableArray<string>.Empty, IsCustomPath: true);
    }
    try {
     string cleanCust = customOnly.Trim().Trim('"', '\'');
     if (Path.IsPathFullyQualified(cleanCust)) PatcherNativeIo.VerifyNoReparseInPath(Path.GetFullPath(cleanCust), allowMissingTail: true);
    } catch (PatcherException ex) when (ex.Code == PatcherCodes.SymlinkOrReparseRejected) {
     return new DiscoveredTarget(targetId, null, null, null, customOnly, ImmutableArray<string>.Empty, IsCustomPath: true);
    }
    return new DiscoveredTarget(targetId, null, null, null, null, ImmutableArray<string>.Empty, IsCustomPath: true, MissingCustomPath: customOnly);
   }

   return new DiscoveredTarget(targetId, null, null, null, reparseHit);
  }

  static bool PathSegmentExistsOrReparse(string fullPath, out bool hasReparse, out string reparseSegment) {
   hasReparse = false;
   reparseSegment = null;
   string root = Path.GetPathRoot(fullPath);
   if (string.IsNullOrEmpty(root)) return false;

   // Walk segments below root to detect dangling symlinks/junctions before File.Exists.
   string rel = fullPath.Substring(root.Length);
   string cur = root.TrimEnd('\\');
   foreach (string part in rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries)) {
    cur = cur + "\\" + part;
    try {
     var attrs = File.GetAttributes(cur);
     if ((attrs & FileAttributes.ReparsePoint) != 0) {
      hasReparse = true;
      reparseSegment = cur;
      return false;
     }
    } catch (FileNotFoundException) {
     return false;
    } catch (DirectoryNotFoundException) {
     return false;
    } catch {
     return false;
    }
   }
   return File.Exists(fullPath);
  }

  static string[] FixtureRelativeCandidates(PatchTargetId targetId) => targetId switch {
   PatchTargetId.Antigravity => new[] {
    @"Antigravity\resources\bin\language_server.exe",
    @"Programs\Antigravity\resources\bin\language_server.exe",
    @"Antigravity\language_server.exe",
    @"resources\bin\language_server.exe"
   },
   PatchTargetId.AntigravityIde => new[] {
    @"Antigravity IDE\resources\app\out\main.js",
    @"Programs\Antigravity IDE\resources\app\out\main.js",
    @"resources\app\out\main.js"
   },
   PatchTargetId.CliAgy => new[] {
    @"agy\agy.exe",
    @"agy\bin\agy.exe",
    @".gemini\bin\agy.exe",
    @"Antigravity\agy.exe",
    @"bin\agy.exe"
   },
   _ => Array.Empty<string>()
  };

  static bool IsAllowedFilename(PatchTargetId targetId, string fullPath) {
   string name = Path.GetFileName(fullPath);
   return targetId switch {
    PatchTargetId.Antigravity => string.Equals(name, "language_server.exe", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(name, "language_server_windows_x64.exe", StringComparison.OrdinalIgnoreCase),
    PatchTargetId.AntigravityIde => string.Equals(name, "main.js", StringComparison.OrdinalIgnoreCase),
    PatchTargetId.CliAgy => string.Equals(name, "agy.exe", StringComparison.OrdinalIgnoreCase),
    PatchTargetId.ClaudeCli => string.Equals(name, "settings.json", StringComparison.OrdinalIgnoreCase),
    PatchTargetId.ClaudeDesktop => string.Equals(name, "claude_desktop_config.json", StringComparison.OrdinalIgnoreCase),
    PatchTargetId.Cline => string.Equals(name, "global-settings.json", StringComparison.OrdinalIgnoreCase),
    _ => false
   };
  }

  static bool IsPackageManagerShimPath(string fullPath) {
   if (string.IsNullOrWhiteSpace(fullPath)) return false;
   return fullPath.IndexOf(@"\scoop\shims\", StringComparison.OrdinalIgnoreCase) >= 0 ||
          fullPath.IndexOf(@"\chocolatey\bin\", StringComparison.OrdinalIgnoreCase) >= 0;
  }

  static IEnumerable<string> OrderVersionDirsDesc(IEnumerable<string> dirs) {
   return dirs.OrderByDescending(d => PatchRuleCatalog.TryParseNormalizedVersion(Path.GetFileName(d), out var v) ? v : new Version(0, 0, 0, 0))
              .ThenByDescending(d => { try { return Directory.GetLastWriteTimeUtc(d); } catch { return DateTime.MinValue; } })
              .ThenByDescending(d => d, StringComparer.OrdinalIgnoreCase);
  }

  static bool IsLocalFixedDrivePath(string fullPath) {
   try {
    if (string.IsNullOrWhiteSpace(fullPath) || !Path.IsPathFullyQualified(fullPath)) return false;
    if (fullPath.StartsWith(@"\\", StringComparison.Ordinal)) return false;
    string root = Path.GetPathRoot(fullPath);
    if (string.IsNullOrWhiteSpace(root)) return false;
    var di = new DriveInfo(root);
    return di.DriveType == DriveType.Fixed;
   } catch {
    return false;
   }
  }

  static string ExtractInstallDirFromRegistryValue(string raw) {
   if (string.IsNullOrWhiteSpace(raw)) return null;
   string s = raw.Trim();
   if (s.StartsWith("\"", StringComparison.Ordinal)) {
    int end = s.IndexOf('"', 1);
    if (end > 1) s = s.Substring(1, end - 1);
   } else {
    int comma = s.IndexOf(',');
    if (comma > 0) s = s.Substring(0, comma);
    int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
    if (exeIdx > 0) s = s.Substring(0, exeIdx + 4);
   }
   s = s.Trim().Trim('"');
   if (string.IsNullOrWhiteSpace(s) || !Path.IsPathFullyQualified(s)) return null;
   try {
    string full = Path.GetFullPath(s);
    if (full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Path.GetDirectoryName(full);
    return full;
   } catch {
    return null;
   }
  }

  static void AddHostCandidates(PatchTargetId targetId, List<(string FilePath, string AllowRoot, string RegistryVersion)> candidates) {
   string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
   string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
   string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
   string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
   string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
   string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

   if (targetId == PatchTargetId.ClaudeCli) {
    if (!string.IsNullOrWhiteSpace(userProfile)) {
     string claudeDir = Path.Combine(userProfile, ".claude");
     candidates.Add((Path.Combine(claudeDir, "settings.json"), claudeDir, "1.0.0"));
    }
    return;
   }

   if (targetId == PatchTargetId.Cline) {
    if (!string.IsNullOrWhiteSpace(userProfile)) {
     string clDir = Path.Combine(userProfile, ".cline", "data", "settings");
     candidates.Add((Path.Combine(clDir, "global-settings.json"), Path.Combine(userProfile, ".cline"), "1.0.0"));
    }
    return;
   }

   if (targetId == PatchTargetId.ClaudeDesktop) {
    if (!string.IsNullOrWhiteSpace(appData)) {
     string cdDir = Path.Combine(appData, "Claude");
     string cdConfig = Path.Combine(cdDir, "claude_desktop_config.json");
     EnsureEmptyJsonConfig(cdDir, cdConfig);
     candidates.Add((cdConfig, cdDir, "1.0.0"));
    }
    return;
   }

   var trustedInstallParents = new[] { localApp, progFiles, progFilesX86, programData }
    .Where(p => !string.IsNullOrWhiteSpace(p))
    .Select(Path.GetFullPath)
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToArray();

   if (targetId == PatchTargetId.Antigravity) {
    foreach (string b in new[] {
     Path.Combine(localApp, "Programs"),
     progFiles,
     progFilesX86,
     localApp
    }) {
     if (string.IsNullOrWhiteSpace(b)) continue;
     string direct = Path.Combine(b, "Antigravity", "resources", "bin", "language_server.exe");
     candidates.Add((direct, Path.Combine(b, "Antigravity"), null));
     candidates.Add((Path.Combine(b, "Antigravity", "resources", "bin", "language_server_windows_x64.exe"), Path.Combine(b, "Antigravity"), null));
     candidates.Add((Path.Combine(b, "Antigravity", "resources", "app", "extensions", "antigravity", "bin", "language_server_windows_x64.exe"), Path.Combine(b, "Antigravity"), null));
     // Allow one level of Antigravity* versioned folder under allowlisted Programs/ProgramFiles.
     if (Directory.Exists(b)) {
      try {
       foreach (string dir in Directory.GetDirectories(b, "Antigravity*")) {
        string name = Path.GetFileName(dir);
        if (string.Equals(name, "Antigravity IDE", StringComparison.OrdinalIgnoreCase)) continue;
        candidates.Add((Path.Combine(dir, "resources", "bin", "language_server.exe"), dir, null));
        candidates.Add((Path.Combine(dir, "resources", "bin", "language_server_windows_x64.exe"), dir, null));
        candidates.Add((Path.Combine(dir, "resources", "app", "extensions", "antigravity", "bin", "language_server_windows_x64.exe"), dir, null));
       }
      } catch { }
     }
    }
     AddUninstallRegistryCandidates(targetId, trustedInstallParents, candidates);
     AddScoopCandidates(userProfile, "antigravity", new[] { @"resources\bin\language_server.exe", @"resources\bin\language_server_windows_x64.exe", "language_server.exe" }, candidates);
     return;
    }

    if (targetId == PatchTargetId.AntigravityIde) {
     foreach (string b in new[] {
      Path.Combine(localApp, "Programs"),
      progFiles,
      progFilesX86
     }) {
      if (string.IsNullOrWhiteSpace(b)) continue;
      string root = Path.Combine(b, "Antigravity IDE");
      candidates.Add((Path.Combine(root, "resources", "app", "out", "main.js"), root, null));
      candidates.Add((Path.Combine(root, "resources", "app", "main.js"), root, null));
     }
     AddUninstallRegistryCandidates(targetId, trustedInstallParents, candidates);
     AddScoopCandidates(userProfile, "antigravity-ide", new[] { @"resources\app\out\main.js", @"resources\app\main.js" }, candidates);
     return;
    }

   if (targetId == PatchTargetId.CliAgy) {
    if (!string.IsNullOrWhiteSpace(localApp)) {
     string agyLocal = Path.Combine(localApp, "agy");
     candidates.Add((Path.Combine(agyLocal, "agy.exe"), agyLocal, null));
     candidates.Add((Path.Combine(agyLocal, "bin", "agy.exe"), agyLocal, null));
     string agProg = Path.Combine(localApp, "Programs", "Antigravity");
     candidates.Add((Path.Combine(agProg, "resources", "bin", "agy.exe"), agProg, null));
     candidates.Add((Path.Combine(agProg, "bin", "agy.exe"), agProg, null));
     candidates.Add((Path.Combine(agProg, "agy.exe"), agProg, null));
    }
    if (!string.IsNullOrWhiteSpace(userProfile)) {
     string gemRoot = Path.Combine(userProfile, ".gemini");
     candidates.Add((Path.Combine(gemRoot, "bin", "agy.exe"), gemRoot, null));
    }
    foreach (string pf in new[] { progFiles, progFilesX86 }) {
     if (string.IsNullOrWhiteSpace(pf)) continue;
     string agPf = Path.Combine(pf, "Antigravity");
     candidates.Add((Path.Combine(agPf, "bin", "agy.exe"), agPf, null));
     candidates.Add((Path.Combine(agPf, "agy.exe"), agPf, null));
    }
    // Scoop: inspect non-reparse versioned directories (skip "current" junction).
    foreach (string scoopRoot in new[] {
     string.IsNullOrWhiteSpace(userProfile) ? null : Path.Combine(userProfile, "scoop", "apps", "agy"),
     Environment.GetEnvironmentVariable("SCOOP") is string s && !string.IsNullOrWhiteSpace(s) ? Path.Combine(s, "apps", "agy") : null
    }) {
     if (string.IsNullOrWhiteSpace(scoopRoot) || !Directory.Exists(scoopRoot)) continue;
     try {
      foreach (string verDir in OrderVersionDirsDesc(Directory.GetDirectories(scoopRoot))) {
       if (string.Equals(Path.GetFileName(verDir), "current", StringComparison.OrdinalIgnoreCase)) continue;
       candidates.Add((Path.Combine(verDir, "agy.exe"), verDir, null));
       candidates.Add((Path.Combine(verDir, "bin", "agy.exe"), verDir, null));
      }
     } catch { }
    }
    // PATH entries (strictly rooted directories, never CWD/relative "." or package manager shims).
    string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
    foreach (string rawEntry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
     string entry = rawEntry.Trim().Trim('"');
     if (string.IsNullOrWhiteSpace(entry) || !Path.IsPathFullyQualified(entry)) continue;
     try {
      string fullDir = Path.GetFullPath(entry);
      string candPath = Path.Combine(fullDir, "agy.exe");
      if (IsPackageManagerShimPath(candPath)) continue;
      if (File.Exists(candPath)) {
       long len = new FileInfo(candPath).Length;
       if (len < 512 * 1024) continue; // Skip tiny launcher/shim stubs in PATH so real Go binary wins.
      }
      candidates.Add((candPath, fullDir, null));
     } catch { }
    }
   }
  }

  static void AddScoopCandidates(
   string userProfile,
   string appPrefix,
   string[] relPaths,
   List<(string FilePath, string AllowRoot, string RegistryVersion)> candidates
  ) {
   foreach (string appsRoot in new[] {
    string.IsNullOrWhiteSpace(userProfile) ? null : Path.Combine(userProfile, "scoop", "apps"),
    Environment.GetEnvironmentVariable("SCOOP") is string s && !string.IsNullOrWhiteSpace(s) ? Path.Combine(s, "apps") : null
   }) {
    if (string.IsNullOrWhiteSpace(appsRoot) || !Directory.Exists(appsRoot)) continue;
    try {
     foreach (string appDir in Directory.GetDirectories(appsRoot, appPrefix + "*")) {
      foreach (string verDir in OrderVersionDirsDesc(Directory.GetDirectories(appDir))) {
       if (string.Equals(Path.GetFileName(verDir), "current", StringComparison.OrdinalIgnoreCase)) continue;
       foreach (string rel in relPaths) {
        candidates.Add((Path.Combine(verDir, rel), verDir, null));
       }
      }
     }
    } catch { }
   }
  }

  static void AddUninstallRegistryCandidates(
   PatchTargetId targetId,
   string[] trustedParents,
   List<(string FilePath, string AllowRoot, string RegistryVersion)> candidates
  ) {
   const string uninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
   var hives = new[] {
    (RegistryHive.CurrentUser, RegistryView.Default),
    (RegistryHive.LocalMachine, RegistryView.Registry64),
    (RegistryHive.LocalMachine, RegistryView.Registry32)
   };

   // Also check well-known per-user Electron-builder NSIS install key if present.
   if (targetId == PatchTargetId.Antigravity || targetId == PatchTargetId.AntigravityIde) {
    try {
     using var nsisKey = Registry.CurrentUser.OpenSubKey(@"Software\121a0be4-63bd-531e-acf8-fc3924c7e984", writable: false);
     string nsisLoc = nsisKey?.GetValue("InstallLocation") as string;
     if (!string.IsNullOrWhiteSpace(nsisLoc) && Path.IsPathFullyQualified(nsisLoc)) {
      string fullLoc = Path.GetFullPath(nsisLoc.Trim().Trim('"'));
      if (IsLocalFixedDrivePath(fullLoc)) {
       if (targetId == PatchTargetId.Antigravity) {
        candidates.Add((Path.Combine(fullLoc, "resources", "bin", "language_server.exe"), fullLoc, null));
        candidates.Add((Path.Combine(fullLoc, "resources", "bin", "language_server_windows_x64.exe"), fullLoc, null));
        candidates.Add((Path.Combine(fullLoc, "resources", "app", "extensions", "antigravity", "bin", "language_server_windows_x64.exe"), fullLoc, null));
       } else {
        candidates.Add((Path.Combine(fullLoc, "resources", "app", "out", "main.js"), fullLoc, null));
        candidates.Add((Path.Combine(fullLoc, "resources", "app", "main.js"), fullLoc, null));
       }
      }
     }
    } catch { }
   }

   foreach (var (hive, view) in hives) {
    try {
     using var baseKey = RegistryKey.OpenBaseKey(hive, view);
     using var uninstall = baseKey.OpenSubKey(uninstallPath, writable: false);
     if (uninstall == null) continue;
     foreach (string subName in uninstall.GetSubKeyNames()) {
      try {
       using var sub = uninstall.OpenSubKey(subName, writable: false);
       if (sub == null) continue;
       string displayName = sub.GetValue("DisplayName") as string;
       string installLoc = sub.GetValue("InstallLocation") as string;
       if (string.IsNullOrWhiteSpace(installLoc)) {
        installLoc = ExtractInstallDirFromRegistryValue(sub.GetValue("DisplayIcon") as string)
                  ?? ExtractInstallDirFromRegistryValue(sub.GetValue("UninstallString") as string);
       }
       string displayVersion = sub.GetValue("DisplayVersion") as string;
       if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(installLoc)) continue;
       if (!Path.IsPathFullyQualified(installLoc)) continue;

       string fullLoc = Path.GetFullPath(installLoc.Trim().Trim('"'));
       if (!trustedParents.Any(p => IsSubPath(p, fullLoc)) && !IsLocalFixedDrivePath(fullLoc)) continue;

       bool isIdeKey = displayName.IndexOf("Antigravity IDE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       subName.Equals("{AA73B3E3-C6C8-45C8-B1DC-4AE56C751432}_is1", StringComparison.OrdinalIgnoreCase);
       bool isAgKey = !isIdeKey && (displayName.IndexOf("Antigravity", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    subName.Equals("121a0be4-63bd-531e-acf8-fc3924c7e984", StringComparison.OrdinalIgnoreCase));

       if (targetId == PatchTargetId.AntigravityIde && (isIdeKey || isAgKey)) {
        candidates.Add((Path.Combine(fullLoc, "resources", "app", "out", "main.js"), fullLoc, displayVersion));
        candidates.Add((Path.Combine(fullLoc, "resources", "app", "main.js"), fullLoc, displayVersion));
       } else if (targetId == PatchTargetId.Antigravity && isAgKey) {
        candidates.Add((Path.Combine(fullLoc, "resources", "bin", "language_server.exe"), fullLoc, displayVersion));
        candidates.Add((Path.Combine(fullLoc, "resources", "bin", "language_server_windows_x64.exe"), fullLoc, displayVersion));
        candidates.Add((Path.Combine(fullLoc, "resources", "app", "extensions", "antigravity", "bin", "language_server_windows_x64.exe"), fullLoc, displayVersion));
       }
      } catch { }
     }
    } catch { }
   }
  }

  // Claude Desktop only writes claude_desktop_config.json after its Developer settings are opened, so on a
  // fresh PC the app is installed (its %APPDATA%\Claude folder exists) but the file is missing and the target
  // looked "not installed". Seed an empty JSON object, which Claude reads as "no settings", so it can be patched.
  // Never follows a reparse point and never overwrites an existing file.
  static void EnsureEmptyJsonConfig(string dir, string file) {
   try {
    if (!Directory.Exists(dir) || File.Exists(file)) return;
    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
    using var fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    fs.Write(new byte[] { (byte)'{', (byte)'}', (byte)'\n' }, 0, 3);
   } catch { }
  }

  static (string Version, string Source) DetectVersion(PatchTargetId targetId, string filePath, string allowRoot, string registryVersion) {
   if (targetId == PatchTargetId.ClaudeCli || targetId == PatchTargetId.ClaudeDesktop || targetId == PatchTargetId.Cline) {
    return ("1.0.0", "Config");
   }
   // 0. Antigravity: rules are written against the APP version (Antigravity.exe / app.asar, e.g. 2.35.2). Newer builds stamp
   //    language_server.exe with its own internal version (e.g. 1.107.0), which must not be compared with those rules.
   if (targetId == PatchTargetId.Antigravity) {
    string up = Path.GetDirectoryName(filePath);
    for (int d = 0; d < 4 && !string.IsNullOrEmpty(up); d++) {
     if (!string.IsNullOrEmpty(allowRoot) && !IsSubPath(allowRoot, up) && !string.Equals(up.TrimEnd('\\'), allowRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) break;
     string appExe = Path.Combine(up, "Antigravity.exe");
     if (File.Exists(appExe)) {
      try {
       var ai = FileVersionInfo.GetVersionInfo(appExe);
       string av = CleanVersionString(!string.IsNullOrWhiteSpace(ai.ProductVersion) ? ai.ProductVersion : ai.FileVersion);
       if (!string.IsNullOrWhiteSpace(av) && av != "0.0.0.0") return (av, "AppExeVersion");
      } catch { }
     }
     foreach (string asar in new[] { Path.Combine(up, "app.asar"), Path.Combine(up, "resources", "app.asar") }) {
      if (!File.Exists(asar)) continue;
      try { string v = AsarReader.TryReadPackageVersion(asar); if (!string.IsNullOrWhiteSpace(v)) return (v, "AsarHeader"); } catch { }
     }
     up = Path.GetDirectoryName(up);
    }
   }

   // 1. PE FileVersionInfo for Windows executables.
   if (targetId == PatchTargetId.Antigravity || targetId == PatchTargetId.CliAgy) {
    try {
     var info = FileVersionInfo.GetVersionInfo(filePath);
     string peVer = !string.IsNullOrWhiteSpace(info.ProductVersion) ? info.ProductVersion : info.FileVersion;
     peVer = CleanVersionString(peVer);
     if (!string.IsNullOrWhiteSpace(peVer) && peVer != "0.0.0.0") {
      return (peVer, "PEFileVersion");
     }
    } catch { }
   }

   if (targetId == PatchTargetId.CliAgy) {
    try {
     string cliDir = Path.GetDirectoryName(filePath);
     string verJson = string.IsNullOrEmpty(cliDir) ? null : Path.Combine(cliDir, "agy.version.json");
     if (!string.IsNullOrEmpty(verJson) && File.Exists(verJson)) {
      byte[] bytes = PatcherNativeIo.ReadAllBytesSafe(verJson, out _);
      string ver = TryParseVersionFromPackageJsonBytes(bytes);
      if (!string.IsNullOrWhiteSpace(ver)) return (ver, "AgyVersionJson");
     }
    } catch { }
   }

   // 1b. For Antigravity IDE 2.9+, read "ideVersion" from resources\app\product.json first.
   if (targetId == PatchTargetId.AntigravityIde) {
    string ideDir = Path.GetDirectoryName(filePath);
    for (int d = 0; d < 4 && !string.IsNullOrEmpty(ideDir); d++) {
     if (!string.IsNullOrEmpty(allowRoot) && !IsSubPath(allowRoot, ideDir) && !string.Equals(ideDir.TrimEnd('\\'), allowRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) break;
     foreach (string prodPath in new[] { Path.Combine(ideDir, "product.json"), Path.Combine(ideDir, "resources", "app", "product.json") }) {
      if (File.Exists(prodPath)) {
       try {
        byte[] bytes = PatcherNativeIo.ReadAllBytesSafe(prodPath, out _);
        using var doc = System.Text.Json.JsonDocument.Parse(bytes);
        if (doc.RootElement.TryGetProperty("ideVersion", out var iv) && iv.ValueKind == System.Text.Json.JsonValueKind.String) {
         string v = CleanVersionString(iv.GetString());
         if (!string.IsNullOrWhiteSpace(v)) return (v, "ProductJsonIdeVersion");
        }
       } catch { }
      }
     }
     ideDir = Path.GetDirectoryName(ideDir);
    }
   }

   // 2. Walk up parent directories within allowRoot to inspect package.json and ASAR archives.
   string dir = Path.GetDirectoryName(filePath);
   for (int depth = 0; depth < 4 && !string.IsNullOrEmpty(dir); depth++) {
    if (!string.IsNullOrEmpty(allowRoot) && !IsSubPath(allowRoot, dir) && !string.Equals(dir.TrimEnd('\\'), allowRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) {
     break;
    }

    foreach (string pkgPath in new[] {
     Path.Combine(dir, "package.json"),
     Path.Combine(dir, "app", "package.json"),
     Path.Combine(dir, "resources", "app", "package.json")
    }) {
     if (File.Exists(pkgPath)) {
      try {
       byte[] bytes = PatcherNativeIo.ReadAllBytesSafe(pkgPath, out _);
       string ver = TryParseVersionFromPackageJsonBytes(bytes);
       if (!string.IsNullOrWhiteSpace(ver)) return (ver, "PackageJson");
      } catch { }
     }
    }

    foreach (string asarName in new[] { "app.asar", "app1.asar" }) {
     foreach (string asarCandidate in new[] { Path.Combine(dir, asarName), Path.Combine(dir, "resources", asarName) }) {
      if (File.Exists(asarCandidate)) {
       try {
        string ver = AsarReader.TryReadPackageVersion(asarCandidate);
        if (!string.IsNullOrWhiteSpace(ver)) return (ver, "AsarHeader");
       } catch { }
      }
     }
    }

    dir = Path.GetDirectoryName(dir);
   }

   // 3. Uninstall registry DisplayVersion (host installs only).
   string cleanReg = CleanVersionString(registryVersion);
   if (!string.IsNullOrWhiteSpace(cleanReg)) {
    return (cleanReg, "UninstallRegistry");
   }

   // 4. Clean-room Go debug/buildinfo module version fallback for Go PE binaries without PE FileVersionInfo.
   if (targetId == PatchTargetId.Antigravity || targetId == PatchTargetId.CliAgy) {
    string goVer = TryReadGoBuildInfoVersion(filePath);
    if (!string.IsNullOrWhiteSpace(goVer)) {
     return (goVer, "GoBuildInfo");
    }
   }

   return (null, null);
  }

  static readonly byte[] GoBuildInfoMagic = new byte[] { 0xFF, (byte)' ', (byte)'G', (byte)'o', (byte)' ', (byte)'b', (byte)'u', (byte)'i', (byte)'l', (byte)'d', (byte)'i', (byte)'n', (byte)'f', (byte)':' };

  internal static string TryReadGoBuildInfoVersion(string filePath) {
   try {
    using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    if (fs.Length < 64 || fs.Length > 256L * 1024 * 1024) return null;
    const int chunkSize = 256 * 1024;
    const int overlap = 4096;
    byte[] buf = new byte[chunkSize + overlap];
    int carry = 0;
    int read;
    while ((read = fs.Read(buf, carry, chunkSize)) > 0) {
     int total = carry + read;
     var span = new ReadOnlySpan<byte>(buf, 0, total);
     int idx = span.IndexOf(GoBuildInfoMagic);
     if (idx >= 0) {
      // Inspect a bounded window right after the buildinfo header for a Go module line: "mod\t<path>\tvX.Y.Z".
      int winLen = Math.Min(total - idx, 8192);
      string text = Encoding.ASCII.GetString(buf, idx, winLen);
      var m = Regex.Match(text, @"(?:^|[\r\n])mod\t[^\t\r\n]+\tv(\d+\.\d+(?:\.\d+)?(?:\.\d+)?)", RegexOptions.CultureInvariant);
      if (m.Success) return CleanVersionString(m.Groups[1].Value);
      var mVer = Regex.Match(text, @"-X=[^\s]*[Vv]ersion=v?(\d+\.\d+(?:\.\d+)?(?:\.\d+)?)", RegexOptions.CultureInvariant);
      if (mVer.Success) return CleanVersionString(mVer.Groups[1].Value);
     }
     carry = Math.Min(overlap, total);
     if (carry > 0) Buffer.BlockCopy(buf, total - carry, buf, 0, carry);
    }
   } catch { }
   return null;
  }

  internal static string TryParseVersionFromPackageJsonBytes(byte[] bytes) {
   try {
    if (bytes == null || bytes.Length == 0) return null;
    ReadOnlySpan<byte> span = bytes;
    if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF) {
     span = span.Slice(3);
    }
    using var doc = JsonDocument.Parse(span.ToArray());
    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
        doc.RootElement.TryGetProperty("version", out var v) &&
        v.ValueKind == JsonValueKind.String) {
     return CleanVersionString(v.GetString());
    }
   } catch { }
   return null;
  }

  static string CleanVersionString(string raw) {
   if (string.IsNullOrWhiteSpace(raw)) return null;
   string trimmed = raw.Trim();
   int plus = trimmed.IndexOf('+');
   if (plus >= 0) trimmed = trimmed.Substring(0, plus);
   return trimmed;
  }

  internal static bool IsSubPath(string rootDir, string childPath) {
   string root = Path.GetFullPath(rootDir).TrimEnd('\\') + "\\";
   string child = Path.GetFullPath(childPath);
   return child.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
          string.Equals(child.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
  }

  static readonly Guid WinTrustActionGenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct WINTRUST_FILE_INFO {
   public uint cbStruct;
   [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
   public IntPtr hFile;
   public IntPtr pgKnownSubject;
  }

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct WINTRUST_DATA {
   public uint cbStruct;
   public IntPtr pPolicyCallbackData;
   public IntPtr pSIPClientData;
   public uint dwUIChoice;
   public uint fdwRevocationChecks;
   public uint dwUnionChoice;
   public IntPtr pFile;
   public uint dwStateAction;
   public IntPtr hWVTStateData;
   [MarshalAs(UnmanagedType.LPWStr)] public string pwszURLReference;
   public uint dwProvFlags;
   public uint dwUIContext;
   public IntPtr pSignatureSettings;
  }

  [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, ref WINTRUST_DATA pWVTData);

  internal static (PatchSignatureState State, string Detail) InspectAuthenticode(string filePath) {
   if (string.IsNullOrWhiteSpace(filePath) || !string.Equals(Path.GetExtension(filePath), ".exe", StringComparison.OrdinalIgnoreCase)) {
    return (PatchSignatureState.NotApplicable, null);
   }
   IntPtr filePtr = IntPtr.Zero;
   var wtd = new WINTRUST_DATA();
   try {
    var fileInfo = new WINTRUST_FILE_INFO {
     cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
     pcwszFilePath = Path.GetFullPath(filePath),
     hFile = IntPtr.Zero,
     pgKnownSubject = IntPtr.Zero
    };
    filePtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
    Marshal.StructureToPtr(fileInfo, filePtr, false);

    wtd = new WINTRUST_DATA {
     cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
     dwUIChoice = 2, // WTD_UI_NONE
     fdwRevocationChecks = 0, // WTD_REVOKE_NONE
     dwUnionChoice = 1, // WTD_CHOICE_FILE
     pFile = filePtr,
     dwStateAction = 1, // WTD_STATEACTION_VERIFY
     dwProvFlags = 0x00001000 // WTD_CACHE_ONLY_URL_RETRIEVAL (never stall offline)
    };

    int hr = WinVerifyTrust(IntPtr.Zero, WinTrustActionGenericVerifyV2, ref wtd);
    const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);
    const int TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003);
    const int TRUST_E_PROVIDER_UNKNOWN = unchecked((int)0x800B0001);
    if (hr == 0) return (PatchSignatureState.Valid, "Authenticode Valid");
    if (hr == TRUST_E_NOSIGNATURE || hr == TRUST_E_SUBJECT_FORM_UNKNOWN || hr == TRUST_E_PROVIDER_UNKNOWN) {
     return (PatchSignatureState.NotSigned, "Not signed");
    }
    return (PatchSignatureState.InvalidOrTampered, $"Signature invalid (0x{hr:X8})");
   } catch (Exception ex) {
    return (PatchSignatureState.NotApplicable, ex.Message);
   } finally {
    if (wtd.hWVTStateData != IntPtr.Zero) {
     wtd.dwStateAction = 2; // WTD_STATEACTION_CLOSE
     try { WinVerifyTrust(IntPtr.Zero, WinTrustActionGenericVerifyV2, ref wtd); } catch { }
    }
    if (filePtr != IntPtr.Zero) {
     try { Marshal.DestroyStructure<WINTRUST_FILE_INFO>(filePtr); } catch { }
     Marshal.FreeCoTaskMem(filePtr);
    }
   }
  }
 }
}
