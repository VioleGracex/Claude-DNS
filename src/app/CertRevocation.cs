using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace AntigravityGeminiDns {
 public enum RevocationVerdict{Good,Revoked,Unknown}

 // Revocation of the certificates of a provider and of Google, the soft way: a certificate that its issuer has EXPLICITLY revoked is refused; when the answer cannot be had
 // (no OCSP/CRL server reachable, which is usual behind blocking) the check does not decide and the ordinary validation (chain, name, dates) stands alone.
 // One look per certificate per six hours (a result is remembered by thumbprint), with a short limit for the lookup, so a blocked network costs one delay, not one per probe.
 public static partial class CertRevocation {
  public static readonly TimeSpan Remember=TimeSpan.FromHours(6);
  public static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(900);
  [ThreadStatic] static X509Certificate2Collection ambientExtraCerts;
  internal static IDisposable WithExtraCertificates(X509Certificate2Collection extras){
   var prev=ambientExtraCerts;ambientExtraCerts=extras;
   return new ExtraScope(prev);
  }
  sealed class ExtraScope:IDisposable {
   readonly X509Certificate2Collection prev;
   public ExtraScope(X509Certificate2Collection prev){this.prev=prev;}
   public void Dispose(){ambientExtraCerts=prev;}
  }
  static partial void OverrideRevocationForTests(X509Certificate2 cert,ref bool handled,ref RevocationVerdict verdict);
  static RevocationVerdict Revocation(X509Certificate2 cert){bool handled=false;RevocationVerdict verdict=default;OverrideRevocationForTests(cert,ref handled,ref verdict);return handled?verdict:Live(cert);}
  static partial void OverrideRevocationTimeForTests(ref bool handled,ref DateTime now);
  static DateTime RevocationNow(){bool handled=false;DateTime now=default;OverrideRevocationTimeForTests(ref handled,ref now);return handled?now:DateTime.UtcNow;}
  static readonly ConcurrentDictionary<string,(RevocationVerdict V,DateTime At)> seen=new ConcurrentDictionary<string,(RevocationVerdict,DateTime)>();

  // Only an explicit revocation counts; "could not find out" (no server reachable, offline) is a separate answer that refuses nothing; other chain problems are not this check's business.
  public static RevocationVerdict Decide(System.Collections.Generic.IEnumerable<X509ChainStatusFlags> statuses) {
   var flags=statuses.ToList();
   if(flags.Any(f=>(f&X509ChainStatusFlags.Revoked)!=0))return RevocationVerdict.Revoked;
   if(flags.Any(f=>(f&(X509ChainStatusFlags.RevocationStatusUnknown|X509ChainStatusFlags.OfflineRevocation))!=0))return RevocationVerdict.Unknown;
   return RevocationVerdict.Good;
  }

  internal static RevocationVerdict Live(X509Certificate2 cert)=>Live(cert,null,null);
  internal static RevocationVerdict Live(X509Certificate2 cert,X509Chain handshakeChain,X509Certificate2Collection extraCerts=null) {
   try{
    using(var chain=new X509Chain()){
     chain.ChainPolicy.RevocationMode=X509RevocationMode.Online;
     chain.ChainPolicy.RevocationFlag=X509RevocationFlag.ExcludeRoot;
     chain.ChainPolicy.UrlRetrievalTimeout=Limit;
     chain.ChainPolicy.VerificationFlags=X509VerificationFlags.NoFlag;
     if(handshakeChain!=null){
      foreach(var elem in handshakeChain.ChainElements){
       if(elem?.Certificate!=null&&!string.Equals(elem.Certificate.Thumbprint,cert.Thumbprint,StringComparison.OrdinalIgnoreCase))
        chain.ChainPolicy.ExtraStore.Add(elem.Certificate);
      }
     }
     if(extraCerts!=null){
      foreach(var extra in extraCerts){
       if(extra!=null&&!string.Equals(extra.Thumbprint,cert.Thumbprint,StringComparison.OrdinalIgnoreCase))
        chain.ChainPolicy.ExtraStore.Add(extra);
      }
     }
     bool built=chain.Build(cert);
     var verdict=Decide(chain.ChainStatus.Select(s=>s.Status));
     return !built&&verdict==RevocationVerdict.Good?RevocationVerdict.Unknown:verdict;
    }
   }catch(Exception){return RevocationVerdict.Unknown;}
  }

  public static RevocationVerdict Check(System.Security.Cryptography.X509Certificates.X509Certificate cert,X509Chain handshakeChain=null)=>Check(cert,handshakeChain,null);
  internal static RevocationVerdict Check(System.Security.Cryptography.X509Certificates.X509Certificate cert,X509Chain handshakeChain,X509Certificate2Collection extraCerts) {
   if(cert==null)return RevocationVerdict.Unknown;
   X509Certificate2 c2;try{c2=new X509Certificate2(cert);}catch(Exception){return RevocationVerdict.Unknown;}
   using(c2){
    string key=c2.Thumbprint??"";
    if(key.Length>0&&seen.TryGetValue(key,out var hit)&&RevocationNow()-hit.At<Remember)return hit.V;
    bool handled=false;RevocationVerdict v=default;OverrideRevocationForTests(c2,ref handled,ref v);
    if(!handled)v=Live(c2,handshakeChain,extraCerts);
    if(key.Length>0)seen[key]=(v,RevocationNow());
    return v;
   }
  }
  public static bool IsRevoked(System.Security.Cryptography.X509Certificates.X509Certificate cert,X509Chain handshakeChain=null)=>Check(cert,handshakeChain,ambientExtraCerts)==RevocationVerdict.Revoked;
  internal static bool IsRevoked(System.Security.Cryptography.X509Certificates.X509Certificate cert,X509Certificate2Collection extraCerts)=>Check(cert,null,extraCerts)==RevocationVerdict.Revoked;

  // For HTTP handlers and SslStream: the policy errors must be none (as before) and the certificate must not be explicitly revoked.
  public static bool Callback(object sender,System.Security.Cryptography.X509Certificates.X509Certificate cert,X509Chain chain,SslPolicyErrors errors)=>errors==SslPolicyErrors.None&&!IsRevoked(cert,chain);
 }
}
