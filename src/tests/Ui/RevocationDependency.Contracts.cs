using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static void RunRevocationDependencyContracts() {
   using var key=RSA.Create(2048);var request=new CertificateRequest("CN=trust-dependency.invalid",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
   using var first=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
   using var second=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
   var saved=CertRevocation.Checker;var savedNow=CertRevocation.Now;
   try {
    CertRevocation.Forget();var now=new DateTime(2026,11,15,0,0,0,DateTimeKind.Utc);var order=new List<char>();int checks=0;RevocationVerdict answer=RevocationVerdict.Good;X509Certificate2 observed=null;
    CertRevocation.Now=()=>{order.Add('T');return now;};
    CertRevocation.Checker=c=>{order.Add('C');checks++;observed=c;return answer;};
    Check(CertRevocation.Check(first)==RevocationVerdict.Good&&new string(order.ToArray())=="CT","revocation dependency: cache miss checks certificate before reading clock");
    Check(observed.Handle==IntPtr.Zero&&first.Handle!=IntPtr.Zero,"revocation dependency: clone disposed while caller certificate remains valid");
    order.Clear();answer=RevocationVerdict.Revoked;
    Check(CertRevocation.Check(first)==RevocationVerdict.Good&&checks==1&&new string(order.ToArray())=="T","revocation dependency: cache hit only reads clock");
    order.Clear();now+=CertRevocation.Remember;
    Check(CertRevocation.Check(first)==RevocationVerdict.Revoked&&checks==2&&new string(order.ToArray())=="TCT","revocation dependency: exact expiry reads hit clock then checker then storage clock");
    order.Clear();answer=RevocationVerdict.Unknown;
    Check(CertRevocation.Check(second)==RevocationVerdict.Unknown&&checks==3&&new string(order.ToArray())=="CT","revocation dependency: distinct certificate has independent cache entry");
    order.Clear();
    Check(CertRevocation.Check(second)==RevocationVerdict.Unknown&&checks==3&&new string(order.ToArray())=="T","revocation dependency: unknown answer cached without becoming revoked");
    CertRevocation.Checker=c=>throw new IOException("checker-must-not-run");CertRevocation.Now=()=>throw new IOException("clock-must-not-run");
    Check(CertRevocation.Check(null)==RevocationVerdict.Unknown,"revocation dependency: missing certificate bypasses both callbacks");
    Check(!CertRevocation.Callback(null,first,null,SslPolicyErrors.RemoteCertificateNameMismatch)&&!CertRevocation.Callback(null,first,null,SslPolicyErrors.RemoteCertificateChainErrors),"revocation dependency: ordinary TLS policy errors short-circuit both callbacks");
    foreach(bool nullDelegate in new[]{false,true}) {
     CertRevocation.Forget();int clocks=0;CertRevocation.Now=()=>{clocks++;return now;};
     CertRevocation.Checker=nullDelegate?null:c=>{observed=c;throw new IOException("fixture-chain");};bool threw=false;
     try{CertRevocation.Check(first);}catch(NullReferenceException){threw=nullDelegate;}catch(IOException e){threw=!nullDelegate&&e.Message=="fixture-chain";}
     Check(threw&&clocks==0,"revocation dependency: checker null/throw propagates before clock, no live fallback");
     if(!nullDelegate)Check(observed.Handle==IntPtr.Zero,"revocation dependency: clone disposed after injected checker exception");
     int retried=0;CertRevocation.Checker=c=>{retried++;return RevocationVerdict.Good;};
     Check(CertRevocation.Check(first)==RevocationVerdict.Good&&retried==1,"revocation dependency: failed checker result was not cached");
    }
    foreach(bool nullClock in new[]{false,true}) {
     CertRevocation.Forget();int checkedCount=0;CertRevocation.Checker=c=>{checkedCount++;observed=c;return RevocationVerdict.Good;};
     CertRevocation.Now=nullClock?null:()=>throw new IOException("fixture-clock");bool threw=false;
     try{CertRevocation.Check(first);}catch(NullReferenceException){threw=nullClock;}catch(IOException e){threw=!nullClock&&e.Message=="fixture-clock";}
     Check(threw&&checkedCount==1&&observed.Handle==IntPtr.Zero,"revocation dependency: clock failure propagates after checker and disposes clone");
     CertRevocation.Now=()=>now;
     Check(CertRevocation.Check(first)==RevocationVerdict.Good&&checkedCount==2,"revocation dependency: clock failure cannot cache successful checker answer");
    }
    CertRevocation.Now=()=>DateTime.MinValue;
    Check(CertRevocation.RevocationTimeEntryForTest()==DateTime.MinValue,"revocation dependency: explicit default DateTime is retained without live fallback");
    CertRevocation.Forget();CertRevocation.Now=()=>now;CertRevocation.Checker=c=>RevocationVerdict.Revoked;
    Check(!CertRevocation.Callback(null,first,null,SslPolicyErrors.None),"revocation dependency: explicit revocation refuses otherwise valid TLS");
    CertRevocation.Forget();CertRevocation.Checker=c=>RevocationVerdict.Unknown;
    Check(CertRevocation.Callback(null,first,null,SslPolicyErrors.None),"revocation dependency: unknown status preserves ordinary TLS decision");
    var revoked=X509ChainStatusFlags.Revoked;var unknown=X509ChainStatusFlags.RevocationStatusUnknown;
    Check(CertRevocation.Decide(new[]{revoked|unknown})==RevocationVerdict.Revoked&&CertRevocation.Decide(new[]{X509ChainStatusFlags.OfflineRevocation})==RevocationVerdict.Unknown,"revocation dependency: explicit revoked precedence and offline uncertainty retained");
    RunRevocationDependencyDrain(first,now);
   }finally{CertRevocation.Checker=saved;CertRevocation.Now=savedNow;CertRevocation.Forget();}
  }
  static void RunRevocationDependencyDrain(X509Certificate2 cert,DateTime now) {
   RunLegacyRevocationWaitFixture(cert,(ok,name)=>Check(ok,"revocation dependency: "+name)).GetAwaiter().GetResult();
   foreach(int failAt in new[]{1,2}) {
    var saved=CertRevocation.Checker;var savedNow=CertRevocation.Now;using var clockEntered=new ManualResetEventSlim();using var releaseClock=new ManualResetEventSlim();
    Func<X509Certificate2,RevocationVerdict> admitted=null;Task<RevocationVerdict> ownedWork=null;Task<bool> fixtureWork=null;int assertions=0;
    try {
     CertRevocation.Now=()=>{clockEntered.Set();releaseClock.Wait();return now;};
     fixtureWork=Task.Run(async()=>{
      try {
       await RunLegacyRevocationWaitFixture(cert,(ok,name)=>{
        if(!ok)throw new InvalidOperationException(name);
        if(++assertions==failAt){admitted=CertRevocation.Checker;throw new IOException("fixture-assertion-"+failAt);}
       },work=>ownedWork=work);return false;
      }catch(IOException e) when(e.Message=="fixture-assertion-"+failAt){return true;}
     });
     bool entered=clockEntered.Wait(5000);
     Check(entered&&admitted!=null&&!fixtureWork.IsCompleted&&ReferenceEquals(CertRevocation.Checker,admitted),
      "revocation dependency: failed assertion waits for owned checker before restoring callback "+failAt);
     releaseClock.Set();
     Check(fixtureWork.GetAwaiter().GetResult()&&ownedWork.IsCompleted&&ReferenceEquals(CertRevocation.Checker,saved),
      "revocation dependency: failure published only after checker drain and restoration "+failAt);
    }finally{
     releaseClock.Set();
     try{if(ownedWork!=null)ownedWork.GetAwaiter().GetResult();if(fixtureWork!=null)fixtureWork.GetAwaiter().GetResult();}
     finally{CertRevocation.Checker=saved;CertRevocation.Now=savedNow;CertRevocation.Forget();}
    }
   }
  }
 }
}
