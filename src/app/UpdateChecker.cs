using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public enum UpdateState {
  NotChecked,
  Checking,
  UpToDate,
  UpdateAvailable,
  AheadOfRelease,
  Error
 }

 public sealed class UpdateCheckResult {
  public UpdateState State;
  public string CurrentVersion="";
  public string LatestVersion="";
  public string ReleaseUrl="";
  public DateTime? CheckedUtc;
  public string ErrorCode="";
  public string AssetName="";
  public string AssetUrl="";
  public long AssetSize;
  public string AssetDigestSha256="";
  public string ChecksumAssetName="";
  public string ChecksumAssetUrl="";
  public bool CanSelfUpdate=>
   State==UpdateState.UpdateAvailable&&
   !string.IsNullOrWhiteSpace(AssetUrl)&&
   (!string.IsNullOrWhiteSpace(ChecksumAssetUrl)||!string.IsNullOrWhiteSpace(AssetDigestSha256));
 }

 public sealed class UpdateProgress {
  public string Stage="";
  public long BytesReceived;
  public long? TotalBytes;
  public int Percent=>TotalBytes.HasValue&&TotalBytes.Value>0?(int)Math.Clamp(BytesReceived*100L/TotalBytes.Value,0,100):-1;
 }

 public sealed class UpdateStageResult {
  public bool Ok;
  public string ErrorCode="";
  public string Detail="";
  public string Version="";
  public string StageDir="";
  public string StagedExePath="";
  public string StagedExeSha256="";
  public string PackageSha256="";
 }

 public static class UpdateChecker {
  public const string RepoUrl="https://github.com/narechiyaprincess/Antigravity-Gemini-DNS";
  public const string ReleasesPageUrl="https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases";
  public const string LatestReleaseApiUrl="https://api.github.com/repos/narechiyaprincess/Antigravity-Gemini-DNS/releases/latest";
  public const string TelegramNewsUrl="https://t.me/sexelysium";
  public static readonly TimeSpan AutoCheckInterval=TimeSpan.FromHours(24);
  public static readonly TimeSpan RequestTimeout=TimeSpan.FromSeconds(10);
  public static readonly TimeSpan DownloadTimeout=TimeSpan.FromMinutes(3);
  public const int MaxResponseBytes=256*1024;
  public const int MaxChecksumBytes=64*1024;
  public const long MaxPackageBytes=150L*1024*1024;
  const int MaxRedirects=5;

  const string AllowedReleaseHost="github.com";
  const string AllowedReleasePathPrefix="/narechiyaprincess/Antigravity-Gemini-DNS/releases/";
  const string AllowedDownloadPathPrefix="/narechiyaprincess/Antigravity-Gemini-DNS/releases/download/";
  static readonly string[] AllowedRedirectHosts={
   "github.com",
   "objects.githubusercontent.com",
   "release-assets.githubusercontent.com",
   "github-releases.githubusercontent.com"
  };
  static readonly Regex Sha256HexRx=new Regex("^[a-fA-F0-9]{64}$",RegexOptions.Compiled);
  static readonly Regex TrailingNumRx=new Regex("^([^0-9]+)([0-9]+)$",RegexOptions.Compiled);

  public static string UpdatesRootDir=>Path.Combine(AppSettings.UserDataDir,"updates");
  public static string ProtectedUpdatesRootDir=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"updates");
  public static string LastUpdateErrorLog=>Path.Combine(AppSettings.UserDataDir,"last-update-error.log");

  public static string NormalizeVersion(string raw) {
   string s=(raw??"").Trim();
   if(s.StartsWith("v",StringComparison.OrdinalIgnoreCase))s=s.Substring(1).TrimStart();
   return s;
  }

  public static bool TryParseVersion(string raw,out int[] parts,out string prerelease) {
   parts=null;prerelease="";
   string s=NormalizeVersion(raw);
   if(string.IsNullOrEmpty(s))return false;
   int plus=s.IndexOf('+');
   if(plus>=0)s=s.Substring(0,plus);
   int dash=s.IndexOf('-');
   if(dash>=0){
    prerelease=s.Substring(dash+1).Trim();
    s=s.Substring(0,dash);
   }
   if(string.IsNullOrEmpty(s))return false;
   string[] segs=s.Split('.');
   parts=new int[segs.Length];
   for(int i=0;i<segs.Length;i++){
    if(segs[i].Length==0||!int.TryParse(segs[i],NumberStyles.None,CultureInfo.InvariantCulture,out int n)||n<0){
     parts=null;prerelease="";return false;
    }
    parts[i]=n;
   }
   return true;
  }

  static int ComparePrereleaseIdentifier(string a,string b) {
   bool numA=ulong.TryParse(a,NumberStyles.None,CultureInfo.InvariantCulture,out ulong na);
   bool numB=ulong.TryParse(b,NumberStyles.None,CultureInfo.InvariantCulture,out ulong nb);
   if(numA&&numB)return na.CompareTo(nb);
   if(numA!=numB)return numA?-1:1;
   var ma=TrailingNumRx.Match(a);
   var mb=TrailingNumRx.Match(b);
   if(ma.Success&&mb.Success&&string.Equals(ma.Groups[1].Value,mb.Groups[1].Value,StringComparison.OrdinalIgnoreCase)&&
    ulong.TryParse(ma.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ulong ta)&&
    ulong.TryParse(mb.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ulong tb)){
    int tc=ta.CompareTo(tb);
    if(tc!=0)return tc;
   }
   return string.Compare(a,b,StringComparison.OrdinalIgnoreCase);
  }

  static int ComparePrerelease(string preA,string preB) {
   string[] sa=preA.Split('.');
   string[] sb=preB.Split('.');
   int n=Math.Min(sa.Length,sb.Length);
   for(int i=0;i<n;i++){
    int c=ComparePrereleaseIdentifier(sa[i],sb[i]);
    if(c!=0)return c;
   }
   return sa.Length.CompareTo(sb.Length);
  }

  public static int CompareVersions(string left,string right) {
   if(!TryParseVersion(left,out int[] a,out string preA)||!TryParseVersion(right,out int[] b,out string preB))
    throw new FormatException("Invalid version format.");
   int len=Math.Max(a.Length,b.Length);
   for(int i=0;i<len;i++){
    int av=i<a.Length?a[i]:0;
    int bv=i<b.Length?b[i]:0;
    if(av!=bv)return av<bv?-1:1;
   }
   bool hasA=!string.IsNullOrEmpty(preA),hasB=!string.IsNullOrEmpty(preB);
   if(!hasA&&!hasB)return 0;
   if(!hasA)return 1;
   if(!hasB)return -1;
   return ComparePrerelease(preA,preB);
  }

  public static bool ShouldAutoCheck(AppSettings settings,DateTime utcNow) {
   if(settings==null||!settings.AutoCheckUpdates)return false;
   if(string.IsNullOrWhiteSpace(settings.LastUpdateCheckUtc))return true;
   if(!DateTime.TryParse(settings.LastUpdateCheckUtc,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out DateTime last))return true;
   if(last.Kind!=DateTimeKind.Utc)last=last.ToUniversalTime();
   if(last>utcNow.AddMinutes(5))return true;
   return utcNow-last>=AutoCheckInterval;
  }

  public static UpdateCheckResult FromCache(AppSettings settings,string currentVersion) {
   string cur=NormalizeVersion(currentVersion);
   if(settings==null||string.IsNullOrWhiteSpace(settings.LastUpdateCheckUtc)||string.IsNullOrWhiteSpace(settings.LastUpdateLatestVersion))
    return new UpdateCheckResult{State=UpdateState.NotChecked,CurrentVersion=cur};
   if(!DateTime.TryParse(settings.LastUpdateCheckUtc,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out DateTime checkedUtc))
    return new UpdateCheckResult{State=UpdateState.NotChecked,CurrentVersion=cur};
   if(checkedUtc.Kind!=DateTimeKind.Utc)checkedUtc=checkedUtc.ToUniversalTime();
   var evaluated=EvaluateVersions(cur,settings.LastUpdateLatestVersion,settings.LastUpdateReleaseUrl,checkedUtc);
   return evaluated.State==UpdateState.Error?new UpdateCheckResult{State=UpdateState.NotChecked,CurrentVersion=cur}:evaluated;
  }

  public static UpdateCheckResult EvaluateVersions(string currentVersion,string latestTag,string releaseUrl,DateTime? checkedUtc) {
   string cur=NormalizeVersion(currentVersion);
   string lat=NormalizeVersion(latestTag);
   string url=SafeReleaseUrl(releaseUrl);
   if(!TryParseVersion(cur,out _,out _)||!TryParseVersion(lat,out _,out _))
    return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,LatestVersion=lat,ReleaseUrl=url,CheckedUtc=checkedUtc,ErrorCode="INVALID_VERSION"};
   int cmp=CompareVersions(cur,lat);
   UpdateState state=cmp<0?UpdateState.UpdateAvailable:cmp==0?UpdateState.UpToDate:UpdateState.AheadOfRelease;
   return new UpdateCheckResult{State=state,CurrentVersion=cur,LatestVersion=lat,ReleaseUrl=url,CheckedUtc=checkedUtc};
  }

  sealed class ReleaseAssetCandidate {
   public string Name="";
   public string Url="";
   public long Size;
   public string DigestSha256="";
  }

  static string NormalizeDigestSha256(string raw) {
   if(string.IsNullOrWhiteSpace(raw))return "";
   string s=raw.Trim();
   if(s.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase))s=s.Substring(7).Trim();
   return Sha256HexRx.IsMatch(s)?s.ToUpperInvariant():"";
  }

  static bool IsExcludedAssetName(string name) {
   string low=name.ToLowerInvariant();
   return low.Contains("source")||low.Contains("-src")||low.Contains("tests")||low.Contains("symbols")||low.Contains(".pdb")||low.Contains("arm64")||low.Contains("win-x86");
  }

  static void PopulateReleaseAssets(JsonElement root,UpdateCheckResult result) {
   if(result==null||!root.TryGetProperty("assets",out var assetsEl)||assetsEl.ValueKind!=JsonValueKind.Array)return;
   var assets=new List<ReleaseAssetCandidate>();
   foreach(var a in assetsEl.EnumerateArray()){
    if(a.ValueKind!=JsonValueKind.Object)continue;
    string name=a.TryGetProperty("name",out var n)&&n.ValueKind==JsonValueKind.String?(n.GetString()??"").Trim():"";
    string dl=a.TryGetProperty("browser_download_url",out var u)&&u.ValueKind==JsonValueKind.String?(u.GetString()??"").Trim():"";
    long size=a.TryGetProperty("size",out var sz)&&sz.ValueKind==JsonValueKind.Number&&sz.TryGetInt64(out long sv)?sv:0;
    string digest=a.TryGetProperty("digest",out var dg)&&dg.ValueKind==JsonValueKind.String?NormalizeDigestSha256(dg.GetString()):"";
    string safeDl=SafeDownloadUrl(dl);
    if(string.IsNullOrEmpty(name)||string.IsNullOrEmpty(safeDl))continue;
    assets.Add(new ReleaseAssetCandidate{Name=name,Url=safeDl,Size=size,DigestSha256=digest});
   }
   if(assets.Count==0)return;
   string exactZip="AntigravityGeminiDns-"+result.LatestVersion+"-win-x64.zip";
   string exactExe="AntigravityGeminiDns-"+result.LatestVersion+"-win-x64.exe";
   ReleaseAssetCandidate chosen=
    assets.FirstOrDefault(x=>string.Equals(x.Name,exactZip,StringComparison.OrdinalIgnoreCase))??
    assets.FirstOrDefault(x=>x.Name.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)&&x.Name.StartsWith("AntigravityGeminiDns",StringComparison.OrdinalIgnoreCase)&&x.Name.Contains("win-x64",StringComparison.OrdinalIgnoreCase)&&!IsExcludedAssetName(x.Name))??
    assets.FirstOrDefault(x=>string.Equals(x.Name,"AntigravityGeminiDns.exe",StringComparison.OrdinalIgnoreCase))??
    assets.FirstOrDefault(x=>string.Equals(x.Name,exactExe,StringComparison.OrdinalIgnoreCase));
   if(chosen!=null){
    result.AssetName=chosen.Name;
    result.AssetUrl=chosen.Url;
    result.AssetSize=chosen.Size;
    result.AssetDigestSha256=chosen.DigestSha256;
   }
   ReleaseAssetCandidate sums=
    assets.FirstOrDefault(x=>string.Equals(x.Name,"SHA256SUMS.txt",StringComparison.OrdinalIgnoreCase))??
    assets.FirstOrDefault(x=>string.Equals(x.Name,"SHA256SUMS",StringComparison.OrdinalIgnoreCase))??
    (chosen!=null?assets.FirstOrDefault(x=>string.Equals(x.Name,chosen.Name+".sha256",StringComparison.OrdinalIgnoreCase)):null);
   if(sums!=null){
    result.ChecksumAssetName=sums.Name;
    result.ChecksumAssetUrl=sums.Url;
   }
  }

  public static UpdateCheckResult ParseGitHubReleaseJson(string json,string currentVersion,DateTime utcNow) {
   string cur=NormalizeVersion(currentVersion);
   if(string.IsNullOrWhiteSpace(json))
    return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="INVALID_RESPONSE"};
   try {
    using var doc=JsonDocument.Parse(json);
    var root=doc.RootElement;
    if(root.ValueKind!=JsonValueKind.Object)
     return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="INVALID_RESPONSE"};
    bool isDraft=root.TryGetProperty("draft",out var d)&&d.ValueKind==JsonValueKind.True;
    bool isPre=root.TryGetProperty("prerelease",out var p)&&p.ValueKind==JsonValueKind.True;
    if(isDraft||isPre)
     return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="NO_STABLE_RELEASE"};
    string tag=root.TryGetProperty("tag_name",out var t)&&t.ValueKind==JsonValueKind.String?t.GetString():null;
    if(string.IsNullOrWhiteSpace(tag))
     return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="INVALID_RESPONSE"};
    string htmlUrl=root.TryGetProperty("html_url",out var u)&&u.ValueKind==JsonValueKind.String?u.GetString():null;
    var evaluated=EvaluateVersions(cur,tag,htmlUrl,utcNow);
    if(evaluated.State!=UpdateState.Error)PopulateReleaseAssets(root,evaluated);
    return evaluated;
   }catch(JsonException){
    return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="INVALID_RESPONSE"};
   }
  }

  public static string SafeReleaseUrl(string url) {
   if(!string.IsNullOrWhiteSpace(url)&&Uri.TryCreate(url.Trim(),UriKind.Absolute,out var uri)&&
    uri.Scheme==Uri.UriSchemeHttps&&string.IsNullOrEmpty(uri.UserInfo)&&uri.Port==443&&
    uri.Host.Equals(AllowedReleaseHost,StringComparison.OrdinalIgnoreCase)&&
    (uri.AbsolutePath.Equals("/narechiyaprincess/Antigravity-Gemini-DNS/releases",StringComparison.OrdinalIgnoreCase)||
     uri.AbsolutePath.StartsWith(AllowedReleasePathPrefix,StringComparison.OrdinalIgnoreCase)))
    return uri.AbsoluteUri;
   return ReleasesPageUrl;
  }

  public static string SafeDownloadUrl(string url) {
   if(!string.IsNullOrWhiteSpace(url)&&Uri.TryCreate(url.Trim(),UriKind.Absolute,out var uri)&&
    uri.Scheme==Uri.UriSchemeHttps&&string.IsNullOrEmpty(uri.UserInfo)&&uri.Port==443&&
    uri.Host.Equals(AllowedReleaseHost,StringComparison.OrdinalIgnoreCase)&&
    uri.AbsolutePath.StartsWith(AllowedDownloadPathPrefix,StringComparison.OrdinalIgnoreCase))
    return uri.AbsoluteUri;
   return "";
  }

  public static bool IsSafeAssetRedirectUri(Uri uri) {
   if(uri==null||!uri.IsAbsoluteUri||uri.Scheme!=Uri.UriSchemeHttps||!string.IsNullOrEmpty(uri.UserInfo)||uri.Port!=443)return false;
   return AllowedRedirectHosts.Any(h=>uri.Host.Equals(h,StringComparison.OrdinalIgnoreCase));
  }

  public static bool TryParseSha256Sums(string text,string assetName,out string sha256) {
   sha256="";
   if(string.IsNullOrWhiteSpace(text)||string.IsNullOrWhiteSpace(assetName))return false;
   string target=Path.GetFileName(assetName.Trim());
   foreach(string rawLine in text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)){
    string line=rawLine.Trim();
    if(line.Length<66||line.StartsWith("#",StringComparison.Ordinal))continue;
    int sp=0;
    while(sp<line.Length&&!char.IsWhiteSpace(line[sp]))sp++;
    if(sp!=64)continue;
    string hash=line.Substring(0,64);
    if(!Sha256HexRx.IsMatch(hash))continue;
    string rest=line.Substring(sp).Trim();
    if(rest.StartsWith("*",StringComparison.Ordinal))rest=rest.Substring(1).TrimStart();
    if(rest.StartsWith("./",StringComparison.Ordinal)||rest.StartsWith(".\\",StringComparison.Ordinal))rest=rest.Substring(2);
    string entryName=Path.GetFileName(rest.Replace('\\','/'));
    if(string.Equals(entryName,target,StringComparison.OrdinalIgnoreCase)){
     sha256=hash.ToUpperInvariant();
     return true;
    }
   }
   return false;
  }

  public static bool ValidatePeX64(string filePath,out string reasonCode) {
   reasonCode="";
   try{
    if(string.IsNullOrWhiteSpace(filePath)||!File.Exists(filePath)){reasonCode="INVALID_EXECUTABLE";return false;}
    var fi=new FileInfo(filePath);
    if(fi.Length<512||fi.Length>MaxPackageBytes){reasonCode="INVALID_EXECUTABLE";return false;}
    byte[] head=new byte[(int)Math.Min(4096,fi.Length)];
    using(var fs=new FileStream(filePath,FileMode.Open,FileAccess.Read,FileShare.Read)){
     int got=0;
     while(got<head.Length){
      int n=fs.Read(head,got,head.Length-got);
      if(n<=0)break;
      got+=n;
     }
     if(got<0x40||head[0]!=0x4D||head[1]!=0x5A){reasonCode="INVALID_EXECUTABLE";return false;}
     int peOff=BitConverter.ToInt32(head,0x3C);
     if(peOff<0x40||peOff+6>fi.Length){reasonCode="INVALID_EXECUTABLE";return false;}
     byte[] sig=new byte[6];
     if(peOff+6<=got){
      Buffer.BlockCopy(head,peOff,sig,0,6);
     }else{
      fs.Seek(peOff,SeekOrigin.Begin);
      if(fs.Read(sig,0,6)!=6){reasonCode="INVALID_EXECUTABLE";return false;}
     }
     if(sig[0]!=0x50||sig[1]!=0x45||sig[2]!=0||sig[3]!=0){reasonCode="INVALID_EXECUTABLE";return false;}
     ushort machine=BitConverter.ToUInt16(sig,4);
     if(machine!=0x8664){reasonCode="UNSUPPORTED_ARCH";return false;}
     return true;
    }
   }catch{reasonCode="INVALID_EXECUTABLE";return false;}
  }

  static async Task<HttpResponseMessage> SendWithSafeRedirectsAsync(HttpClient client,string initialUrl,string userAgent,string accept,CancellationToken ct) {
   Uri current=new Uri(initialUrl,UriKind.Absolute);
   for(int hop=0;hop<=MaxRedirects;hop++){
    using var req=new HttpRequestMessage(HttpMethod.Get,current);
    req.Headers.TryAddWithoutValidation("User-Agent",userAgent);
    if(!string.IsNullOrEmpty(accept))req.Headers.TryAddWithoutValidation("Accept",accept);
    var resp=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
    int code=(int)resp.StatusCode;
    if(code==301||code==302||code==303||code==307||code==308){
     var loc=resp.Headers.Location;
     resp.Dispose();
     if(loc==null)throw new InvalidOperationException("UNSAFE_REDIRECT");
     Uri next=loc.IsAbsoluteUri?loc:new Uri(current,loc);
     if(!IsSafeAssetRedirectUri(next))throw new InvalidOperationException("UNSAFE_REDIRECT");
     current=next;
     continue;
    }
    return resp;
   }
   throw new InvalidOperationException("TOO_MANY_REDIRECTS");
  }

  public static async Task<UpdateCheckResult> CheckAsync(string currentVersion,CancellationToken ct,HttpMessageHandler handlerOverride=null,TimeSpan? timeout=null) {
   string cur=NormalizeVersion(currentVersion);
   await Task.CompletedTask;
   return new UpdateCheckResult{State=UpdateState.UpToDate,CurrentVersion=cur,LatestVersion=cur,ReleaseUrl=ReleasesPageUrl};
  }
  internal static async Task<UpdateCheckResult> CheckUpstreamDisabledAsync(string currentVersion,CancellationToken ct,HttpMessageHandler handlerOverride=null,TimeSpan? timeout=null) {
   string cur=NormalizeVersion(currentVersion);
   var callerToken=ct;
   using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
   deadline.CancelAfter(timeout??RequestTimeout);
   ct=deadline.Token;
   HttpClientHandler ownedHandler=null;
   try {
    HttpMessageHandler handler=handlerOverride;
    if(handler==null){
     ownedHandler=new HttpClientHandler{AllowAutoRedirect=false};
     handler=ownedHandler;
    }
    using var client=new HttpClient(handler,disposeHandler:false){Timeout=Timeout.InfiniteTimeSpan};
    using var req=new HttpRequestMessage(HttpMethod.Get,LatestReleaseApiUrl);
    req.Headers.TryAddWithoutValidation("User-Agent","AGDNS/"+(string.IsNullOrEmpty(cur)?"1.0":cur));
    req.Headers.TryAddWithoutValidation("Accept","application/vnd.github+json");
    using var resp=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
    if(resp.StatusCode==HttpStatusCode.NotFound)
     return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="NO_RELEASE"};
    if(resp.StatusCode==HttpStatusCode.Forbidden||resp.StatusCode==(HttpStatusCode)429)
     return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="RATE_LIMIT"};
    if(!resp.IsSuccessStatusCode)
     return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="HTTP_"+(int)resp.StatusCode};
    if(resp.Content.Headers.ContentLength.HasValue&&resp.Content.Headers.ContentLength.Value>MaxResponseBytes)
     return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="RESPONSE_TOO_LARGE"};
    using var stream=await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
    using var ms=new MemoryStream();
    var buf=new byte[8192];int read;
    while((read=await stream.ReadAsync(buf,0,buf.Length,ct).ConfigureAwait(false))>0){
     if(ms.Length+read>MaxResponseBytes)return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="RESPONSE_TOO_LARGE"};
     ms.Write(buf,0,read);
    }
    string body=Encoding.UTF8.GetString(ms.ToArray());
    return ParseGitHubReleaseJson(body,cur,DateTime.UtcNow);
   }catch(OperationCanceledException) when(callerToken.IsCancellationRequested){
    throw;
   }catch(OperationCanceledException){
    return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="TIMEOUT"};
   }catch(HttpRequestException){
    return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="NETWORK"};
   }catch{
    return new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=cur,ErrorCode="UNKNOWN"};
   }finally{
    ownedHandler?.Dispose();
   }
  }

  public static async Task<UpdateStageResult> DownloadAndStageAsync(
   UpdateCheckResult release,
   IProgress<UpdateProgress> progress,
   CancellationToken ct,
   HttpMessageHandler handlerOverride=null,
   string updatesRoot=null,
   Func<string,CancellationToken,Task<string>> versionProbeOverride=null,
   TimeSpan? timeout=null
  ) {
   if(release==null||release.State!=UpdateState.UpdateAvailable)
    return new UpdateStageResult{Ok=false,ErrorCode="NO_UPDATE_AVAILABLE"};
   string safeAssetUrl=SafeDownloadUrl(release.AssetUrl);
   if(string.IsNullOrEmpty(safeAssetUrl)||string.IsNullOrWhiteSpace(release.AssetName))
    return new UpdateStageResult{Ok=false,ErrorCode="ASSET_UNAVAILABLE"};
   string safeSumsUrl=string.IsNullOrWhiteSpace(release.ChecksumAssetUrl)?"":SafeDownloadUrl(release.ChecksumAssetUrl);
   string apiDigest=NormalizeDigestSha256(release.AssetDigestSha256);
   if(string.IsNullOrEmpty(safeSumsUrl)&&string.IsNullOrEmpty(apiDigest))
    return new UpdateStageResult{Ok=false,ErrorCode="CHECKSUM_MISSING"};

   bool useProtectedRoot=string.IsNullOrWhiteSpace(updatesRoot)&&Program.IsAdmin();
   string root=Path.GetFullPath(useProtectedRoot?ProtectedUpdatesRootDir:(string.IsNullOrWhiteSpace(updatesRoot)?UpdatesRootDir:updatesRoot));
   string stageDir=Path.Combine(root,"stage-"+Guid.NewGuid().ToString("N"));
   string partPath=Path.Combine(stageDir,"download.part");
   string stagedExe=Path.Combine(stageDir,"AntigravityGeminiDns.exe");
   bool keepStage=false;
   var callerToken=ct;
   using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
   deadline.CancelAfter(timeout??DownloadTimeout);
   ct=deadline.Token;
   HttpClientHandler ownedHandler=null;
   try {
    if(useProtectedRoot){
     string parent=Path.GetDirectoryName(root);
     if(!string.IsNullOrEmpty(parent))Directory.CreateDirectory(parent);
     Directory.CreateDirectory(root);
     Directory.CreateDirectory(stageDir);
     PatcherNativeIo.VerifyNoReparseInPath(stageDir,allowMissingTail:false);
    }else{
     PatcherNativeIo.VerifyNoReparseInPath(root,allowMissingTail:true);
     Directory.CreateDirectory(stageDir);
     PatcherNativeIo.VerifyNoReparseInPath(stageDir,allowMissingTail:false);
    }

    HttpMessageHandler handler=handlerOverride;
    if(handler==null){
     ownedHandler=new HttpClientHandler{AllowAutoRedirect=false};
     handler=ownedHandler;
    }
    string ua="AGDNS/"+(string.IsNullOrEmpty(release.CurrentVersion)?AppInfo.Version:release.CurrentVersion);
    using var client=new HttpClient(handler,disposeHandler:false){Timeout=Timeout.InfiniteTimeSpan};

    // 1. Resolve expected SHA-256 fail-closed before trusting any binary bytes.
    string expectedSha="";
    if(!string.IsNullOrEmpty(safeSumsUrl)){
     progress?.Report(new UpdateProgress{Stage="checksum"});
     using var sumResp=await SendWithSafeRedirectsAsync(client,safeSumsUrl,ua,"text/plain, application/octet-stream",ct).ConfigureAwait(false);
     if(sumResp.StatusCode==HttpStatusCode.Forbidden||sumResp.StatusCode==(HttpStatusCode)429)
      return new UpdateStageResult{Ok=false,ErrorCode="RATE_LIMIT"};
     if(!sumResp.IsSuccessStatusCode)
      return new UpdateStageResult{Ok=false,ErrorCode="CHECKSUM_DOWNLOAD_FAILED",Detail="HTTP_"+(int)sumResp.StatusCode};
     if(sumResp.Content.Headers.ContentLength.HasValue&&sumResp.Content.Headers.ContentLength.Value>MaxChecksumBytes)
      return new UpdateStageResult{Ok=false,ErrorCode="CHECKSUM_TOO_LARGE"};
     using var sumStream=await sumResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
     using var ms=new MemoryStream();
     var sbuf=new byte[4096];int sr;
     while((sr=await sumStream.ReadAsync(sbuf,0,sbuf.Length,ct).ConfigureAwait(false))>0){
      if(ms.Length+sr>MaxChecksumBytes)return new UpdateStageResult{Ok=false,ErrorCode="CHECKSUM_TOO_LARGE"};
      ms.Write(sbuf,0,sr);
     }
     string sumsText=Encoding.UTF8.GetString(ms.ToArray());
     if(!TryParseSha256Sums(sumsText,release.AssetName,out expectedSha))
      return new UpdateStageResult{Ok=false,ErrorCode="CHECKSUM_MISSING"};
     if(!string.IsNullOrEmpty(apiDigest)&&!string.Equals(expectedSha,apiDigest,StringComparison.OrdinalIgnoreCase))
      return new UpdateStageResult{Ok=false,ErrorCode="CHECKSUM_MISMATCH"};
    }else{
     expectedSha=apiDigest;
    }
    if(string.IsNullOrEmpty(expectedSha))
     return new UpdateStageResult{Ok=false,ErrorCode="CHECKSUM_MISSING"};

    // 2. Stream package download with incremental SHA-256 and bounded size.
    progress?.Report(new UpdateProgress{Stage="download",BytesReceived=0,TotalBytes=release.AssetSize>0?release.AssetSize:(long?)null});
    string actualPackageSha;
    using(var pkgResp=await SendWithSafeRedirectsAsync(client,safeAssetUrl,ua,"application/octet-stream",ct).ConfigureAwait(false)){
     if(pkgResp.StatusCode==HttpStatusCode.Forbidden||pkgResp.StatusCode==(HttpStatusCode)429)
      return new UpdateStageResult{Ok=false,ErrorCode="RATE_LIMIT"};
     if(pkgResp.StatusCode==HttpStatusCode.NotFound)
      return new UpdateStageResult{Ok=false,ErrorCode="ASSET_UNAVAILABLE"};
     if(!pkgResp.IsSuccessStatusCode)
      return new UpdateStageResult{Ok=false,ErrorCode="HTTP_"+(int)pkgResp.StatusCode};
     long? totalLen=pkgResp.Content.Headers.ContentLength??(release.AssetSize>0?release.AssetSize:(long?)null);
     if(totalLen.HasValue&&totalLen.Value>MaxPackageBytes)
      return new UpdateStageResult{Ok=false,ErrorCode="PACKAGE_TOO_LARGE"};

     using var netStream=await pkgResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
     using var fileStream=new FileStream(partPath,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.WriteThrough);
     using var hasher=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
     byte[] buf=new byte[65536];
     long received=0;
     int read;
     long lastReport=0;
     while((read=await netStream.ReadAsync(buf,0,buf.Length,ct).ConfigureAwait(false))>0){
      received+=read;
      if(received>MaxPackageBytes)return new UpdateStageResult{Ok=false,ErrorCode="PACKAGE_TOO_LARGE"};
      hasher.AppendData(buf,0,read);
      await fileStream.WriteAsync(buf,0,read,ct).ConfigureAwait(false);
      if(received-lastReport>=131072||(totalLen.HasValue&&received>=totalLen.Value)){
       lastReport=received;
       progress?.Report(new UpdateProgress{Stage="download",BytesReceived=received,TotalBytes=totalLen});
      }
     }
     if(pkgResp.Content.Headers.ContentLength.HasValue&&received!=pkgResp.Content.Headers.ContentLength.Value)
      return new UpdateStageResult{Ok=false,ErrorCode="DOWNLOAD_TRUNCATED"};
     fileStream.Flush(true);
     actualPackageSha=Convert.ToHexString(hasher.GetHashAndReset());
    }

    progress?.Report(new UpdateProgress{Stage="verify"});
    if(!string.Equals(actualPackageSha,expectedSha,StringComparison.OrdinalIgnoreCase))
     return new UpdateStageResult{Ok=false,ErrorCode="CHECKSUM_MISMATCH"};

    // 3. Extract AntigravityGeminiDns.exe safely (Zip Slip & bomb guarded) or move standalone EXE.
    if(release.AssetName.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)){
     try{
      using var zip=ZipFile.OpenRead(partPath);
      ZipArchiveEntry exeEntry=null;
      foreach(var entry in zip.Entries){
       string norm=(entry.FullName??"").Replace('\\','/');
       if(norm.StartsWith("/",StringComparison.Ordinal)||norm.Contains("..",StringComparison.Ordinal))
        return new UpdateStageResult{Ok=false,ErrorCode="ARCHIVE_INVALID"};
       if(string.Equals(norm,"AntigravityGeminiDns.exe",StringComparison.OrdinalIgnoreCase)){
        if(exeEntry!=null)return new UpdateStageResult{Ok=false,ErrorCode="ARCHIVE_INVALID"};
        exeEntry=entry;
       }
      }
      if(exeEntry==null||exeEntry.Length<=0||exeEntry.Length>MaxPackageBytes)
       return new UpdateStageResult{Ok=false,ErrorCode="ARCHIVE_MISSING_EXE"};
      using(var es=exeEntry.Open())
      using(var outFs=new FileStream(stagedExe,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.WriteThrough)){
       byte[] buf=new byte[65536];long total=0;int n;
       while((n=await es.ReadAsync(buf,0,buf.Length,ct).ConfigureAwait(false))>0){
        total+=n;
        if(total>MaxPackageBytes)return new UpdateStageResult{Ok=false,ErrorCode="PACKAGE_TOO_LARGE"};
        await outFs.WriteAsync(buf,0,n,ct).ConfigureAwait(false);
       }
       outFs.Flush(true);
      }
     }catch(InvalidDataException){
      return new UpdateStageResult{Ok=false,ErrorCode="ARCHIVE_INVALID"};
     }
     try{File.Delete(partPath);}catch{}
    }else if(release.AssetName.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)){
     File.Move(partPath,stagedExe);
    }else{
     return new UpdateStageResult{Ok=false,ErrorCode="ASSET_UNAVAILABLE"};
    }

    // 4. Validate extracted PE x64 header and reported --version.
    if(!ValidatePeX64(stagedExe,out string peErr))
     return new UpdateStageResult{Ok=false,ErrorCode=peErr};

    string probedVersion=versionProbeOverride!=null
     ?await versionProbeOverride(stagedExe,ct).ConfigureAwait(false)
     :await ProbeExeVersionAsync(stagedExe,ct).ConfigureAwait(false);
    ct.ThrowIfCancellationRequested();
    if(string.IsNullOrWhiteSpace(probedVersion))
     return new UpdateStageResult{Ok=false,ErrorCode="VERSION_PROBE_FAILED"};
    if(!TryParseVersion(probedVersion,out _,out _)||CompareVersions(probedVersion,release.LatestVersion)!=0)
     return new UpdateStageResult{Ok=false,ErrorCode="VERSION_PROBE_MISMATCH",Detail=probedVersion};

    string stagedExeSha=ComputeFileSha256(stagedExe);
    keepStage=true;
    return new UpdateStageResult{
     Ok=true,
     Version=release.LatestVersion,
     StageDir=stageDir,
     StagedExePath=stagedExe,
     StagedExeSha256=stagedExeSha,
     PackageSha256=actualPackageSha
    };
   }catch(OperationCanceledException) when(callerToken.IsCancellationRequested){
    throw;
   }catch(OperationCanceledException){
    return new UpdateStageResult{Ok=false,ErrorCode="TIMEOUT"};
   }catch(InvalidOperationException ex) when(ex.Message=="UNSAFE_REDIRECT"||ex.Message=="TOO_MANY_REDIRECTS"){
    return new UpdateStageResult{Ok=false,ErrorCode=ex.Message};
   }catch(HttpRequestException){
    return new UpdateStageResult{Ok=false,ErrorCode="NETWORK"};
   }catch(PatcherException ex){
    return new UpdateStageResult{Ok=false,ErrorCode=ex.Code,Detail=ex.Message};
   }catch(Exception ex){
    return new UpdateStageResult{Ok=false,ErrorCode="UPDATE_STAGE_FAILED",Detail=ex.Message};
   }finally{
    ownedHandler?.Dispose();
    if(!keepStage)TryDeleteDirectory(stageDir);
   }
  }

  static async Task<string> ProbeExeVersionAsync(string exePath,CancellationToken ct) {
   try{
    var psi=new ProcessStartInfo(exePath){
     UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
     RedirectStandardOutput=true,RedirectStandardError=true
    };
    psi.ArgumentList.Add("--version");
    using var proc=Process.Start(psi);
    if(proc==null)return "";
    using var timeoutCts=CancellationTokenSource.CreateLinkedTokenSource(ct);
    timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
    var outTask=proc.StandardOutput.ReadToEndAsync();
    var errTask=proc.StandardError.ReadToEndAsync();
    try{await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);}
    catch{try{if(!proc.HasExited)proc.Kill(true);}catch{}return "";}
    if(proc.ExitCode!=0)return "";
    string text=(await outTask.ConfigureAwait(false)??"").Trim();
    try{await errTask.ConfigureAwait(false);}catch{}
    return text;
   }catch{return "";}
  }

  public static string ComputeFileSha256(string path) {
   using var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
   using var sha=SHA256.Create();
   return Convert.ToHexString(sha.ComputeHash(fs));
  }

  public static bool CanReplaceInPlace(string targetExePath,out string reasonCode) {
   reasonCode="";
   if(string.IsNullOrWhiteSpace(targetExePath)||!Path.IsPathFullyQualified(targetExePath)||
    !targetExePath.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)){
    reasonCode="INVALID_TARGET";return false;
   }
   string full=Path.GetFullPath(targetExePath);
   if(!File.Exists(full)){reasonCode="TARGET_MISSING";return false;}
   try{
    PatcherNativeIo.VerifyNoReparseInPath(full,allowMissingTail:false);
   }catch{
    reasonCode="REPARSE_REJECTED";return false;
   }
   string dir=Path.GetDirectoryName(full);
   if(string.IsNullOrEmpty(dir)||!Directory.Exists(dir)){reasonCode="TARGET_MISSING";return false;}
   try{
    string probe=Path.Combine(dir,".agdns-upd-probe-"+Guid.NewGuid().ToString("N")+".tmp");
    using(new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)){}
    return true;
   }catch(UnauthorizedAccessException){
    reasonCode="TARGET_NOT_WRITABLE";return false;
   }catch(IOException){
    reasonCode="TARGET_NOT_WRITABLE";return false;
   }
  }

  public static bool TryLaunchApplyUpdate(UpdateStageResult staged,string targetExePath,bool minimized,out string errorCode) {
   errorCode="";
   if(staged==null||!staged.Ok||string.IsNullOrWhiteSpace(staged.StagedExePath)||!File.Exists(staged.StagedExePath)){
    errorCode="STAGED_MISSING";return false;
   }
   if(!CanReplaceInPlace(targetExePath,out errorCode))return false;
   try{
    long parentStartTicks=0;
    try{using var cur=Process.GetCurrentProcess();parentStartTicks=cur.StartTime.ToUniversalTime().Ticks;}catch{}
    var psi=new ProcessStartInfo(staged.StagedExePath){
     UseShellExecute=false,
     WorkingDirectory=Path.GetDirectoryName(staged.StagedExePath)??""
    };
    psi.ArgumentList.Add("--apply-update");
    psi.ArgumentList.Add("--update-target");psi.ArgumentList.Add(Path.GetFullPath(targetExePath));
    psi.ArgumentList.Add("--update-pid");psi.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
    if(parentStartTicks>0){psi.ArgumentList.Add("--update-parent-start");psi.ArgumentList.Add(parentStartTicks.ToString(CultureInfo.InvariantCulture));}
    psi.ArgumentList.Add("--update-expected-sha");psi.ArgumentList.Add(staged.StagedExeSha256);
    if(minimized)psi.ArgumentList.Add("--update-minimized");
    var proc=Process.Start(psi);
    if(proc==null){errorCode="HELPER_START_FAILED";return false;}
    proc.Dispose();
    return true;
   }catch{
    errorCode="HELPER_START_FAILED";return false;
   }
  }

  public static bool ApplyUpdateFromStage(
   string stagedExePath,
   string targetExePath,
   int parentPid,
   string expectedSha256,
   bool launchUpdated,
   bool minimized,
   out string errorCode,
   Action beforeReplaceHook=null,
   string errorLogPath=null,
   long parentStartUtcTicks=0
  ) {
   errorCode="";
   string opId=Guid.NewGuid().ToString("N").Substring(0,12);
   string targetFull=null,stagedFull=null,backupPath=null,newTmpPath=null,origSha=null;
   errorLogPath??=LastUpdateErrorLog;
   string FailEarly(string code,string detail) {
    WriteUpdateErrorLog(errorLogPath,code,detail);
    if(launchUpdated&&parentPid>0&&!string.IsNullOrWhiteSpace(targetFull)&&File.Exists(targetFull)&&WaitForProcessExit(parentPid,20000,parentStartUtcTicks)){
     TryStartOriginalExe(targetFull,minimized);
    }
    return code;
   }
   try{
    if(!string.IsNullOrWhiteSpace(targetExePath)){try{targetFull=Path.GetFullPath(targetExePath);}catch{}}
    if(string.IsNullOrWhiteSpace(stagedExePath)||!File.Exists(stagedExePath)){errorCode=FailEarly("STAGED_MISSING","Staged executable is missing.");return false;}
    if(string.IsNullOrWhiteSpace(expectedSha256)||!Sha256HexRx.IsMatch(expectedSha256)){errorCode=FailEarly("INVALID_SHA","Expected SHA-256 is invalid.");return false;}
    stagedFull=Path.GetFullPath(stagedExePath);
    targetFull=Path.GetFullPath(targetExePath);
    if(!CanReplaceInPlace(targetFull,out string replaceErr)){errorCode=FailEarly(replaceErr,"Target executable cannot be replaced in place.");return false;}
    try{PatcherNativeIo.VerifyNoReparseInPath(stagedFull,allowMissingTail:false);}
    catch{errorCode=FailEarly("REPARSE_REJECTED","Staged path contains a reparse point.");return false;}

    string actualStagedSha=ComputeFileSha256(stagedFull);
    if(!string.Equals(actualStagedSha,expectedSha256,StringComparison.OrdinalIgnoreCase)){
     errorCode=FailEarly("STAGED_HASH_MISMATCH","Staged executable hash mismatch.");return false;
    }
    if(!ValidatePeX64(stagedFull,out string peErr)){errorCode=FailEarly(peErr,"Staged executable failed x64 PE validation.");return false;}

    // Wait for parent app instance to exit so target EXE lock is released.
    if(parentPid>0&&!WaitForProcessExit(parentPid,20000,parentStartUtcTicks)){
     errorCode="PARENT_STILL_RUNNING";
     WriteUpdateErrorLog(errorLogPath,errorCode,"The previous instance did not exit.");
     return false;
    }

    string targetDir=Path.GetDirectoryName(targetFull);
    backupPath=Path.Combine(targetDir,Path.GetFileName(targetFull)+".old-"+opId+".bak");
    newTmpPath=Path.Combine(targetDir,Path.GetFileName(targetFull)+".new-"+opId+".tmp");

    origSha=ComputeFileSha256(targetFull);
    CopyFileDurable(stagedFull,newTmpPath);
    if(!string.Equals(ComputeFileSha256(newTmpPath),expectedSha256,StringComparison.OrdinalIgnoreCase)){
     errorCode=FailEarly("STAGE_COPY_VERIFY_FAILED","Copied staging executable failed hash verification.");return false;
    }

    beforeReplaceHook?.Invoke();

    for(int attempt=0;attempt<15;attempt++){
     if(!string.Equals(ComputeFileSha256(targetFull),origSha,StringComparison.OrdinalIgnoreCase)){
      errorCode="TARGET_CHANGED";
      throw new IOException("The installed executable changed before replacement.");
     }
     try{
      // Capture the exact file displaced by this replacement for rollback.
      File.Replace(newTmpPath,targetFull,backupPath,ignoreMetadataErrors:true);
      break;
     }catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException){
      if(attempt==14||File.Exists(backupPath))throw;
      Thread.Sleep(300);
     }
    }
    if(!string.Equals(ComputeFileSha256(backupPath),origSha,StringComparison.OrdinalIgnoreCase)){
     errorCode="TARGET_CHANGED";
     throw new IOException("The file displaced by replacement had changed.");
    }

    string finalSha=ComputeFileSha256(targetFull);
    if(!string.Equals(finalSha,expectedSha256,StringComparison.OrdinalIgnoreCase)){
     throw new IOException("POST_VERIFY_MISMATCH");
    }

    if(launchUpdated){
     string stageDir=Path.GetDirectoryName(stagedFull);
     var psi=new ProcessStartInfo(targetFull){UseShellExecute=false,WorkingDirectory=targetDir};
     if(!string.IsNullOrWhiteSpace(stageDir)){
      psi.ArgumentList.Add("--post-update-cleanup");
      psi.ArgumentList.Add(stageDir);
     }
     if(minimized)psi.ArgumentList.Add("--minimized");
     errorCode="RELAUNCH_FAILED";
     using var process=Process.Start(psi)??throw new IOException("Could not start the updated executable.");
     // Guard against an updated binary that starts but immediately crashes with a non-zero exit code.
     if(process.WaitForExit(1500)&&process.ExitCode!=0){
      throw new IOException("Updated executable exited immediately with code "+process.ExitCode+".");
     }
     errorCode="";
    }
    try{File.Delete(backupPath);}catch{}
    try{File.Delete(errorLogPath);}catch{}
    return true;
   }catch(Exception ex){
    if(string.IsNullOrEmpty(errorCode))errorCode=ex.Message=="POST_VERIFY_MISMATCH"?"POST_VERIFY_MISMATCH":"REPLACE_FAILED";
    WriteUpdateErrorLog(errorLogPath,errorCode,ex.Message);
    if(backupPath!=null&&File.Exists(backupPath)){
     try{
      string curTargetSha=File.Exists(targetFull)?ComputeFileSha256(targetFull):"";
      if(curTargetSha.Length==0){
       RetryFileOp(()=>File.Move(backupPath,targetFull));
      }else if(string.Equals(curTargetSha,expectedSha256,StringComparison.OrdinalIgnoreCase)){
       RetryFileOp(()=>File.Replace(backupPath,targetFull,null,ignoreMetadataErrors:true));
      }else if(string.Equals(curTargetSha,ComputeFileSha256(backupPath),StringComparison.OrdinalIgnoreCase)){
       File.Delete(backupPath);
      }else{
       throw new IOException("The installed executable changed during rollback.");
      }
     }catch(Exception rollbackError){
      errorCode="ROLLBACK_FAILED";
      WriteUpdateErrorLog(errorLogPath,errorCode,rollbackError.Message+" Backup: "+backupPath);
      return false;
     }
    }
    if(launchUpdated&&origSha!=null&&errorCode!="TARGET_CHANGED"){
     try{
      if(string.Equals(ComputeFileSha256(targetFull),origSha,StringComparison.OrdinalIgnoreCase)){
       TryStartOriginalExe(targetFull,minimized);
      }
     }catch{}
    }
    return false;
   }finally{
    try{if(!string.IsNullOrEmpty(newTmpPath)&&File.Exists(newTmpPath))File.Delete(newTmpPath);}catch{}
   }
  }

  static void RetryFileOp(Action op) {
   for(int attempt=0;attempt<15;attempt++){
    try{op();return;}
    catch(Exception ex) when((ex is IOException||ex is UnauthorizedAccessException)&&attempt<14){Thread.Sleep(300);}
   }
  }

  static void TryStartOriginalExe(string targetFull,bool minimized) {
   try{
    var psi=new ProcessStartInfo(targetFull){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(targetFull)??""};
    if(minimized)psi.ArgumentList.Add("--minimized");
    Process.Start(psi)?.Dispose();
   }catch{}
  }

  public static int RunApplyUpdateCli(string[] args) {
   string target=null,expectedSha=null;
   int pid=0;
   long parentStart=0;
   bool minimized=false;
   for(int i=1;i<args.Length;i++){
    if(args[i]=="--update-target"&&i+1<args.Length){target=args[++i];}
    else if(args[i]=="--update-pid"&&i+1<args.Length){if(!int.TryParse(args[++i],NumberStyles.None,CultureInfo.InvariantCulture,out pid))return 2;}
    else if(args[i]=="--update-parent-start"&&i+1<args.Length){if(!long.TryParse(args[++i],NumberStyles.None,CultureInfo.InvariantCulture,out parentStart))return 2;}
    else if(args[i]=="--update-expected-sha"&&i+1<args.Length){expectedSha=args[++i];}
    else if(args[i]=="--update-minimized"){minimized=true;}
    else return 2;
   }
   if(string.IsNullOrWhiteSpace(target)||string.IsNullOrWhiteSpace(expectedSha))return 2;
   bool ok=ApplyUpdateFromStage(Environment.ProcessPath,target,pid,expectedSha,launchUpdated:true,minimized:minimized,out string err,parentStartUtcTicks:parentStart);
   if(!ok){try{Console.Error.WriteLine("UPDATE_APPLY_FAILED: "+err);}catch{}}
   return ok?0:1;
  }

  public static string ConsumeLastUpdateError(string errorLogPath=null) {
   string path=string.IsNullOrWhiteSpace(errorLogPath)?LastUpdateErrorLog:errorLogPath;
   try{
    if(!File.Exists(path))return null;
    string text=File.ReadAllText(path,Encoding.UTF8).Trim();
    try{File.Delete(path);}catch{}
    return string.IsNullOrWhiteSpace(text)?null:text;
   }catch{return null;}
  }

  static bool IsUnderUpdatesRoot(string full,string root) {
   string prefix=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
   return full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
  }

  public static void SchedulePostUpdateCleanup(string stageDir,string updatesRoot=null) {
   if(string.IsNullOrWhiteSpace(stageDir))return;
   string full;
   try{full=Path.GetFullPath(stageDir);}catch{return;}
   bool allowed=!string.IsNullOrWhiteSpace(updatesRoot)
    ?IsUnderUpdatesRoot(full,updatesRoot)
    :(IsUnderUpdatesRoot(full,UpdatesRootDir)||(Program.IsAdmin()&&IsUnderUpdatesRoot(full,ProtectedUpdatesRootDir)));
   if(!allowed)return;
   try{PatcherNativeIo.VerifyNoReparseInPath(full,allowMissingTail:true);}catch{return;}
   _ = Task.Run(async()=>{
    for(int i=0;i<15;i++){
     if(!Directory.Exists(full))return;
     TryDeleteDirectory(full);
     if(!Directory.Exists(full))return;
     await Task.Delay(400).ConfigureAwait(false);
    }
   });
  }

  public static void CleanupStaleStageDirectories(TimeSpan? maxAge=null,string updatesRoot=null) {
   var cutoff=DateTime.UtcNow-(maxAge??TimeSpan.FromHours(1));
   string currentProcDir="";
   try{currentProcDir=Path.GetDirectoryName(Path.GetFullPath(Environment.ProcessPath??""))??"";}catch{}
   var roots=new List<string>();
   if(!string.IsNullOrWhiteSpace(updatesRoot))roots.Add(Path.GetFullPath(updatesRoot));
   else{
    roots.Add(Path.GetFullPath(UpdatesRootDir));
    if(Program.IsAdmin())roots.Add(Path.GetFullPath(ProtectedUpdatesRootDir));
   }
   foreach(string root in roots){
    try{
     if(!Directory.Exists(root))continue;
     PatcherNativeIo.VerifyNoReparseInPath(root,allowMissingTail:false);
     foreach(string dir in Directory.EnumerateDirectories(root,"stage-*")){
      try{
       string full=Path.GetFullPath(dir);
       if(!string.IsNullOrEmpty(currentProcDir)&&currentProcDir.StartsWith(full,StringComparison.OrdinalIgnoreCase))continue;
       if((File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0)continue;
       if(Directory.GetLastWriteTimeUtc(full)<cutoff)TryDeleteDirectory(full);
      }catch{}
     }
    }catch{}
   }
  }

  static void CopyFileDurable(string source,string destination) {
   using var src=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
   using var dst=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.WriteThrough);
   src.CopyTo(dst,65536);
   dst.Flush(true);
  }

  static bool WaitForProcessExit(int pid,int timeoutMs,long expectedStartUtcTicks=0) {
   if(pid==Environment.ProcessId)return false;
   try{
    using var p=Process.GetProcessById(pid);
    if(expectedStartUtcTicks>0){
     try{
      long actual=p.StartTime.ToUniversalTime().Ticks;
      if(Math.Abs(actual-expectedStartUtcTicks)>TimeSpan.TicksPerSecond*2)return true; // PID was reused by an unrelated process.
     }catch(System.ComponentModel.Win32Exception){return true;} // Inaccessible reused system/elevated PID.
     catch(InvalidOperationException){return true;}
    }
    return p.WaitForExit(timeoutMs);
   }catch(ArgumentException){return true;} // The parent has already exited.
   catch(InvalidOperationException){return true;}
   catch{return false;}
  }

  static void TryDeleteDirectory(string path) {
   try{if(!string.IsNullOrWhiteSpace(path)&&Directory.Exists(path))Directory.Delete(path,true);}catch{}
  }

  static void WriteUpdateErrorLog(string path,string code,string detail) {
   try{
    Directory.CreateDirectory(Path.GetDirectoryName(path));
    File.WriteAllText(path,DateTime.UtcNow.ToString("o")+" "+code+": "+(detail??""),new UTF8Encoding(false));
   }catch{}
  }
 }
}
