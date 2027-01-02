using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // Supervises tg-ws-proxy-rs (MIT, valnesfjord / Flowseal): a local MTProto proxy that carries Telegram Desktop
 // over WebSocket to Telegram's DCs (with Cloudflare fallbacks), so Telegram works where raw TCP is blocked.
 // The verified engine ships embedded in AiDns.exe (with its MIT licenses) and is extracted on first use;
 // AI DNS never downloads it. A local NetZapret copy or a user-picked file can still be imported, and every
 // engine is checked against the known release hash. The child process lives in a kill-on-close job object so it can never outlive AI DNS.
 internal sealed class TgProxyManager : IDisposable {
  public const string EngineFile = "tg-ws-proxy.exe";
  // SHA-256 of the tg-ws-proxy-rs 2.7.3 Windows release shipped by NetZapret (verified by NetZapret against upstream SHA256SUMS)
  static readonly Dictionary<string, string> KnownReleases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
   ["6CB96D0B73C63A0D3F101849B83E96D5A93984A179E450633722E4AB72D63FE9"] = "2.7.3"
  };

  public static string EngineDir => Path.Combine(AppSettings.UserDataDir, "engines", "tg-ws-proxy");
  public static string ManagedEnginePath => Path.Combine(EngineDir, EngineFile);

  readonly object gate = new object();
  readonly List<string> log = new List<string>();
  readonly Action<string, string> appLog;
  readonly Action changed;
  Process proc;
  IntPtr job = IntPtr.Zero;
  bool wantRunning;
  int restarts;
  DateTime restartWindow = DateTime.MinValue;

  public string State { get; private set; } = "Stopped";   // Stopped, Starting, Listening, Error, MissingEngine
  public string Detail { get; private set; } = "";
  public string LocalLink { get; private set; } = "";
  public string LanLink { get; private set; } = "";
  public string ListenAddress { get; private set; } = "";
  public string EngineVersion { get; private set; } = "";
  public bool EngineVerified { get; private set; }
  public string EngineSha { get; private set; } = "";
  public DateTime? StartedAt { get; private set; }

  public TgProxyManager(Action<string, string> appLog, Action changed) { this.appLog = appLog; this.changed = changed; }

  public string[] LogSnapshot(int max = 200) { lock (gate) return log.Skip(Math.Max(0, log.Count - max)).ToArray(); }
  public void ClearLog() { lock (gate) log.Clear(); changed?.Invoke(); }

  void AddLog(string line) {
   if (string.IsNullOrWhiteSpace(line)) return;
   line = Regex.Replace(line, @"\x1B\[[0-9;]*[A-Za-z]", "");          // ANSI colours
   line = Regex.Replace(line, @"secret=(dd|ee)?[0-9a-fA-F]{16,}", "secret=<hidden>");
   line = Regex.Replace(line, @"(Secret:\s*)""?[0-9a-fA-F]{16,}""?", "$1<hidden>");
   line = Regex.Replace(line, @"^\d{4}-\d\d-\d\dT(\d\d:\d\d:\d\d)\.\d+Z\s+", "$1 ");
   string lvl = Regex.IsMatch(line, @"ERROR") ? "ERROR" : Regex.IsMatch(line, @"WARN") ? "WARN" : "INFO";
   FileLog.Write("TG", lvl, line);
   lock (gate) {
    log.Add(line.TrimEnd());
    if (log.Count > 600) log.RemoveRange(0, log.Count - 600);
   }
  }

  // ---------- engine discovery / import ----------
  public static IEnumerable<string> CandidateSources() {
   var list = new List<string>();
   try {
    foreach (var d in DriveInfo.GetDrives()) {
     if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
     list.Add(Path.Combine(d.RootDirectory.FullName, "NetZapret", "engines", "tg-ws-proxy", EngineFile));
    }
   } catch { }
   foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "\\Programs", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads" })
    if (!string.IsNullOrWhiteSpace(root)) list.Add(Path.Combine(root, "NetZapret", "engines", "tg-ws-proxy", EngineFile));
   list.Add(Path.Combine(AppContext.BaseDirectory, "engines", "tg-ws-proxy", EngineFile));
   return list.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
  }

  public static string ResolveEngine(AppSettings s) {
   if (File.Exists(ManagedEnginePath)) return ManagedEnginePath;
   if (!string.IsNullOrWhiteSpace(s.TgProxyEnginePath) && File.Exists(s.TgProxyEnginePath)) return s.TgProxyEnginePath;
   return null;
  }

  // Copies a local tg-ws-proxy.exe (and the MIT license files beside it) into AI DNS's own engine folder.
  public (bool Ok, string Detail) Import(string sourceExe) {
   try {
    if (string.IsNullOrWhiteSpace(sourceExe) || !File.Exists(sourceExe)) return (false, "Engine file not found");
    if (!string.Equals(Path.GetFileName(sourceExe), EngineFile, StringComparison.OrdinalIgnoreCase)) return (false, "Pick tg-ws-proxy.exe");
    Stop();
    Directory.CreateDirectory(EngineDir);
    File.Copy(sourceExe, ManagedEnginePath, true);
    string srcDir = Path.GetDirectoryName(sourceExe);
    foreach (var lic in Directory.EnumerateFiles(srcDir, "LICENSE*"))
     File.Copy(lic, Path.Combine(EngineDir, Path.GetFileName(lic)), true);
    InspectEngine(ManagedEnginePath);
    string msg = EngineVerified ? $"Imported tg-ws-proxy {EngineVersion} (hash verified)" : "Imported tg-ws-proxy (unknown build — hash not in the verified list)";
    appLog?.Invoke(EngineVerified ? "OK" : "WARN", msg);
    return (true, msg);
   } catch (Exception ex) {
    return (false, "Import failed: " + ex.Message);
   }
  }

  // The verified 2.7.3 engine and its MIT licenses are embedded in AiDns.exe, so no NetZapret install is needed.
  // Extracts them into the managed engine folder when it is missing or not a verified build; the extracted
  // bytes are hash-checked before the file is put in place.
  public (bool Ok, string Detail) EnsureBundled() {
   try {
    if (File.Exists(ManagedEnginePath)) { InspectEngine(ManagedEnginePath); if (EngineVerified) return (true, ""); }
    var asm = typeof(TgProxyManager).Assembly;
    using var res = asm.GetManifestResourceStream("engines.tg-ws-proxy.exe");
    if (res == null) return (false, "No bundled engine in this build");
    using var ms = new MemoryStream(); res.CopyTo(ms); byte[] bytes = ms.ToArray();
    string sha = Convert.ToHexString(SHA256.HashData(bytes));
    if (!KnownReleases.TryGetValue(sha, out string ver)) return (false, "Bundled engine failed its hash check");
    Stop();
    Directory.CreateDirectory(EngineDir);
    string tmp = ManagedEnginePath + ".tmp";
    File.WriteAllBytes(tmp, bytes);
    File.Move(tmp, ManagedEnginePath, true);
    foreach (var name in new[] { "LICENSE", "LICENSE-Flowseal-tg-ws-proxy.txt" }) {
     using var lr = asm.GetManifestResourceStream("engines." + name);
     if (lr == null) continue;
     using var lf = File.Create(Path.Combine(EngineDir, name)); lr.CopyTo(lf);
    }
    InspectEngine(ManagedEnginePath);
    string msg = $"Installed bundled tg-ws-proxy {ver} (hash verified)";
    appLog?.Invoke("OK", msg);
    return (true, msg);
   } catch (Exception ex) {
    return (false, "Bundled engine install failed: " + ex.Message);
   }
  }

  public void InspectEngine(string path) {
   EngineSha = ""; EngineVerified = false; EngineVersion = "";
   if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
   try {
    using var fs = File.OpenRead(path);
    EngineSha = Convert.ToHexString(SHA256.HashData(fs));
    if (KnownReleases.TryGetValue(EngineSha, out string v)) { EngineVerified = true; EngineVersion = v; }
    else EngineVersion = "unverified";
   } catch { }
  }

  // ---------- lifecycle ----------
  public static string EnsureSecret(AppSettings s) {
   if (string.IsNullOrWhiteSpace(s.TgProxySecret) || !Regex.IsMatch(s.TgProxySecret, "^[0-9a-f]{32}$")) {
    s.TgProxySecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    s.Save();
   }
   FileLog.AddSecret(s.TgProxySecret);
   return s.TgProxySecret;
  }

  public static string DetectLanIp() {
   try {
    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()) {
     if (ni.OperationalStatus != OperationalStatus.Up) continue;
     if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
     string d = (ni.Description + " " + ni.Name).ToLowerInvariant();
     if (d.Contains("virtual") || d.Contains("vpn") || d.Contains("wintun") || d.Contains("wireguard") || d.Contains("tap-") || d.Contains("hyper-v") || d.Contains("vmware")) continue;
     var props = ni.GetIPProperties();
     if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) continue;
     foreach (var ua in props.UnicastAddresses) {
      if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
      byte[] b = ua.Address.GetAddressBytes();
      if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)) return ua.Address.ToString();
     }
    }
   } catch { }
   return "";
  }

  static bool PortBusy(int port) {
   try {
    return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(ep => ep.Port == port);
   } catch { return false; }
  }

  string[] BuildArgs(AppSettings s, bool printLinks) {
   var a = new List<string> { "--port", s.TgProxyPort.ToString(), "--secret", EnsureSecret(s), "--default-domains" };
   if (s.TgProxyAllowLan) {
    a.Add("--host"); a.Add("0.0.0.0");
    string lan = DetectLanIp();
    if (!string.IsNullOrWhiteSpace(lan)) { a.Add("--link-ip"); a.Add(lan); }
   } else {
    a.Add("--host"); a.Add("127.0.0.1");
    a.Add("--link-ip"); a.Add("127.0.0.1");
   }
   // direct WebSocket tier: without --dc-ip the engine only has Cloudflare routes, which many networks block
   a.Add("--dc-ip"); a.Add("2:149.154.167.220");
   a.Add("--dc-ip"); a.Add("4:149.154.167.220");
   a.Add("--cf-balance");   // spread over all CF domains instead of retrying the first one
   // port-80 retry when the TLS WebSocket to Cloudflare times out (TLS-MITM / SNI-throttling networks)
   if (s.TgProxyCfHttpFallback) a.Add("--cf-http-fallback");
   string worker = NormalizeWorkerDomain(s.TgProxyWorkerDomain);
   if (worker != null) { a.Add("--cf-worker-domain"); a.Add(worker); }
   string outbound = s.TgProxyUseSystemProxy ? SystemProxyUri() : null;
   if (outbound != null) { a.Add("--outbound-proxy"); a.Add(outbound); a.Add("--no-proxy"); a.Add("localhost,127.0.0.1,[::1]"); }
   else a.Add("--no-outbound-proxy");
   if (printLinks) a.Add("--print-links");
   return a.ToArray();
  }

  // A bare hostname (my-tg.user.workers.dev) or null. Accepts a pasted https:// URL and strips path/port.
  public static string NormalizeWorkerDomain(string v) {
   if (string.IsNullOrWhiteSpace(v)) return null;
   string h = v.Trim().ToLowerInvariant();
   int i = h.IndexOf("://"); if (i >= 0) h = h.Substring(i + 3);
   i = h.IndexOfAny(new[] { '/', '?', '#', ':' }); if (i >= 0) h = h.Substring(0, i);
   h = h.TrimEnd('.');
   if (h.Length < 4 || h.Length > 253 || !h.Contains('.')) return null;
   return System.Text.RegularExpressions.Regex.IsMatch(h, @"^(?!-)[a-z0-9-]{1,63}(?<!-)(\.(?!-)[a-z0-9-]{1,63}(?<!-))+$") ? h : null;
  }

  // The Windows system proxy (a VPN/proxy app such as Vair, v2rayN, Clash) when it is on and answering.
  // tg-ws-proxy ignores WinINet settings, so without this it would bypass the VPN the PC relies on.
  public static string SystemProxyUri(bool probe = true) {
   try {
    var sp = SiteDoctor.ReadSystemProxy();
    if (!sp.Enabled || string.IsNullOrWhiteSpace(sp.Server)) return null;
    string uri = SiteDoctor.ProxyUriFor(sp.Server);
    if (!probe) return uri;
    var u = new Uri(uri);
    using var c = new TcpClient();
    if (!c.ConnectAsync(u.Host, u.Port).Wait(800) || !c.Connected) return null;   // proxy app not running
    return uri;
   } catch { return null; }
  }

  static ProcessStartInfo Psi(string exe, IEnumerable<string> args) {
   var psi = new ProcessStartInfo { FileName = exe, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(exe) };
   foreach (var x in args) psi.ArgumentList.Add(x);
   // the engine honours HTTPS_PROXY/ALL_PROXY; keep AI DNS's own environment from steering it into a proxy
   psi.Environment.Remove("HTTPS_PROXY"); psi.Environment.Remove("ALL_PROXY"); psi.Environment.Remove("HTTP_PROXY");
   return psi;
  }

  // Ask the engine itself for the exact tg:// links (binds nothing), instead of guessing the secret prefix.
  async Task ResolveLinksAsync(string exe, AppSettings s) {
   LocalLink = ""; LanLink = "";
   try {
    using var p = Process.Start(Psi(exe, BuildArgs(s, true)));
    var outTask = p.StandardOutput.ReadToEndAsync();
    if (!p.WaitForExit(6000)) { try { p.Kill(); } catch { } }
    string text = await outTask;
    foreach (var line in text.Split('\n')) {
     var m = Regex.Match(line, @"tg://proxy\?\S+");
     if (!m.Success) continue;
     string url = m.Value.Trim();
     if (url.Contains("server=127.0.0.1")) { if (LocalLink == "") LocalLink = url; }
     else if (LanLink == "") LanLink = url;
    }
   } catch { }
   if (LocalLink == "") {
    string sec = EnsureSecret(s);
    // padded-intermediate ("dd") is the engine's default inbound mode, as its startup banner reports
    LocalLink = $"tg://proxy?server=127.0.0.1&port={s.TgProxyPort}&secret=dd{sec}";
   } else if (s.TgProxyAllowLan && LanLink == "") {
    string lan = DetectLanIp();
    if (lan != "") LanLink = LocalLink.Replace("server=127.0.0.1", "server=" + lan);
   }
   if (!s.TgProxyAllowLan) LanLink = "";
  }

  public async Task StartAsync(AppSettings s) {
   string exe = ResolveEngine(s);
   InspectEngine(exe);
   if (exe == null) { SetState("MissingEngine", "tg-ws-proxy.exe could not be installed from this build — import it or pick the file"); return; }
   if (!Gone(proc)) return;
   if (s.TgProxyPort < 1 || s.TgProxyPort > 65535) s.TgProxyPort = 1443;
   KillStaleEngine(exe);
   if (PortBusy(s.TgProxyPort)) {
    SetState("Error", $"Port {s.TgProxyPort} is already in use (another proxy such as NetZapret may be running) — stop it or choose another port");
    return;
   }
   wantRunning = true;
   SetState("Starting", "Starting tg-ws-proxy…");
   await ResolveLinksAsync(exe, s);
   try {
    var args = BuildArgs(s, false);
    int oi = Array.IndexOf(args, "--outbound-proxy");
    AddLog("[AI DNS] route: direct WebSocket (DC2/DC4) → Cloudflare fallbacks (balanced)" + (oi >= 0 ? " · via system proxy " + args[oi + 1] : " · no outbound proxy"));
    var p = new Process { StartInfo = Psi(exe, args), EnableRaisingEvents = true };
    p.OutputDataReceived += (_, e) => OnEngineLine(e.Data);
    p.ErrorDataReceived += (_, e) => OnEngineLine(e.Data);
    p.Exited += (_, __) => OnExited(p, s);
    p.Start();
    AttachToJob(p);
    p.BeginOutputReadLine();
    p.BeginErrorReadLine();
    proc = p;
    StartedAt = DateTime.Now;
    ListenAddress = (s.TgProxyAllowLan ? "0.0.0.0" : "127.0.0.1") + ":" + s.TgProxyPort;
    AddLog($"[AI DNS] started tg-ws-proxy (PID {p.Id}) on {ListenAddress}");
    appLog?.Invoke("OK", $"TG Proxy started on {ListenAddress}");
    _ = WatchListeningAsync(p, s.TgProxyPort);
   } catch (Exception ex) {
    wantRunning = false;
    SetState("Error", "Could not start tg-ws-proxy: " + ex.Message);
   }
  }

  async Task WatchListeningAsync(Process p, int port) {
   for (int i = 0; i < 40; i++) {
    await Task.Delay(250);
    if (proc != p || Gone(p)) return;
    if (PortBusy(port)) { if (State == "Starting") SetState("Listening", "Listening on " + ListenAddress); return; }
   }
   if (proc == p && !Gone(p) && State == "Starting") SetState("Error", "tg-ws-proxy started but is not listening — see the log");
  }

  // Stop() disposes the process while others still look at it: a disposed one is gone, not an error.
  static bool Gone(Process p) { try { return p == null || p.HasExited; } catch (InvalidOperationException) { return true; } }

  void OnEngineLine(string line) {
   if (line == null) return;
   AddLog(line);
   if (line.Contains("Listening on") && State == "Starting") SetState("Listening", "Listening on " + ListenAddress);
   else changed?.Invoke();
  }

  void OnExited(Process p, AppSettings s) {
   int code = -1; try { code = p.ExitCode; } catch { }
   if (proc != p) return;
   proc = null;
   StartedAt = null;
   AddLog($"[AI DNS] tg-ws-proxy exited (code {code})");
   if (!wantRunning) { SetState("Stopped", ""); return; }
   // auto-restart, at most 3 times a minute
   if (DateTime.UtcNow - restartWindow > TimeSpan.FromMinutes(1)) { restartWindow = DateTime.UtcNow; restarts = 0; }
   if (++restarts <= 3) {
    SetState("Starting", $"Engine exited (code {code}) — restarting ({restarts}/3)…");
    _ = Task.Delay(1500).ContinueWith(_ => { if (wantRunning) _ = StartAsync(s); });
   } else {
    wantRunning = false;
    SetState("Error", $"tg-ws-proxy keeps exiting (code {code}) — see the log");
    appLog?.Invoke("WARN", "TG Proxy stopped after repeated crashes");
   }
  }

  public void Stop() {
   wantRunning = false;
   var p = proc;
   proc = null;
   if (p != null) {
    try { if (!p.HasExited) { p.Kill(true); p.WaitForExit(3000); } } catch { }
    try { p.Dispose(); } catch { }
    AddLog("[AI DNS] tg-ws-proxy stopped");
    appLog?.Invoke("INFO", "TG Proxy stopped");
   }
   StartedAt = null;
   if (State != "MissingEngine") SetState("Stopped", "");
  }

  public bool IsRunning => !Gone(proc);

  // An engine left behind by a crashed AI DNS (same exe path) would hold the port.
  static void KillStaleEngine(string exe) {
   try {
    string full = Path.GetFullPath(exe);
    foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(EngineFile))) {
     using (p) {
      try {
       string path = p.MainModule?.FileName;
       if (path != null && string.Equals(Path.GetFullPath(path), full, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(2000); }
      } catch { }
     }
    }
   } catch { }
  }

  void SetState(string state, string detail) {
   State = state; Detail = detail ?? "";
   if (!string.IsNullOrWhiteSpace(detail)) AddLog("[AI DNS] " + state + (detail != "" ? " — " + detail : ""));
   changed?.Invoke();
  }

  // ---------- kill-on-close job object ----------
  void AttachToJob(Process p) {
   try {
    if (job == IntPtr.Zero) {
     job = CreateJobObject(IntPtr.Zero, null);
     var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
     info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
     int len = Marshal.SizeOf(info);
     IntPtr ptr = Marshal.AllocHGlobal(len);
     try { Marshal.StructureToPtr(info, ptr, false); SetInformationJobObject(job, 9, ptr, (uint)len); } finally { Marshal.FreeHGlobal(ptr); }
    }
    AssignProcessToJobObject(job, p.Handle);
   } catch { }
  }

  public void Dispose() {
   Stop();
   if (job != IntPtr.Zero) { try { CloseHandle(job); } catch { } job = IntPtr.Zero; }
  }

  [StructLayout(LayoutKind.Sequential)]
  struct JOBOBJECT_BASIC_LIMIT_INFORMATION {
   public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
   public uint LimitFlags;
   public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
   public uint ActiveProcessLimit;
   public UIntPtr Affinity;
   public uint PriorityClass, SchedulingClass;
  }
  [StructLayout(LayoutKind.Sequential)]
  struct IO_COUNTERS { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }
  [StructLayout(LayoutKind.Sequential)]
  struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION {
   public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
   public IO_COUNTERS IoInfo;
   public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
  }
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string name);
  [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint len);
  [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
 }
}
