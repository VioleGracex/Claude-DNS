#if TESTS
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // Bridge on/off result, window updates and the background log.
 public static partial class OfflineTests {
  static Zapret.TestRow Row(string name,int ok,string upload,string video)=>new(){name=name,ok=ok,err=63-ok,discord="ok",youtube="partial",upload=upload,video=video,videoOk=video=="ok"?3:0,mode="ws-fake",started=true,failed=video=="ok"?new():new(){"YouTubeVideoRedirect"}};
  static void ZapretTestTests(){
   var rows=new System.Collections.Generic.List<Zapret.TestRow>{Row("a",58,"fail","fail"),Row("b",57,"ok","fail"),Row("c",40,"ok","fail"),Row("d",3,"fail","fail")};
   Check(Zapret.Best(rows)=="b","zapret test: a method that can upload beats one with a check more that cannot");
   var asked=new System.Collections.Generic.List<string>();
   Zapret.TuneVideo(rows,Zapret.YtModes,(n,m)=>{asked.Add(n+":"+m);return n=="b"&&m=="ws-disorder"?3:0;});
   Check(Zapret.Best(rows)=="b"&&rows[1].video=="ok"&&rows[1].mode=="ws-disorder"&&rows[1].ok==60&&rows[1].err==3&&rows[1].youtube=="ok","zapret test: the YouTube mode that reaches video is kept with the best method");
   Check(asked.SequenceEqual(new[]{"b:disabled","b:ws-disorder"}),"zapret test: stops as soon as the best method has video, never repeats a tested mode");
   asked.Clear();Zapret.TuneVideo(rows,Zapret.YtModes,(n,m)=>{asked.Add(n);return 3;});
   Check(asked.Count==0,"zapret test: nothing more to try when video already works");
   var none=new System.Collections.Generic.List<Zapret.TestRow>{Row("a",58,"ok","fail"),Row("b",57,"ok","fail")};
   Zapret.TuneVideo(none,Zapret.YtModes,(n,m)=>2);
   Check(none.All(r=>r.video=="fail"&&r.mode=="ws-fake")&&Zapret.Best(none)=="a","zapret test: a mode that works only sometimes is not taken");

   var fast=new System.Collections.Generic.List<Zapret.TestRow>{Row("a",58,"ok","ok"),Row("b",56,"ok","ok"),Row("c",50,"ok","ok"),Row("d",57,"fail","ok")};
   (fast[0].discordMs,fast[0].discordOpen)=(90,900);(fast[1].discordMs,fast[1].discordOpen)=(80,200);(fast[2].discordMs,fast[2].discordOpen)=(10,20);(fast[3].discordMs,fast[3].discordOpen)=(10,20);
   Check(Zapret.Best(fast)=="b","zapret test: of equally good methods the one where Discord is fastest wins, never one that does less");
   fast[1].discordMs=0;Check(Zapret.Best(fast)=="a","zapret test: a method without a measured delay is not called faster");
   Check(new Line(640,10,true,9.9,0.4).Slow&&!new Line(2,1000,true,0,0).Slow&&!Line.None.Slow,"line check: a slow router answer is a busy line, no answer is not");
   {
    var web=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);web.Start();
    try{
     var serve=Task.Run(async()=>{using var c=await web.AcceptTcpClientAsync();var s=c.GetStream();var b=new byte[4096];for(int i=0;i<4;i++){if(await s.ReadAsync(b)==0)return;await Task.Delay(i==0?400:60);await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n"));}});
     var m=Zapret.MeasureDiscord("http://127.0.0.1:"+((System.Net.IPEndPoint)web.LocalEndpoint).Port+"/",1).GetAwaiter().GetResult();
     Check(m.Answer>=50&&m.Answer<350&&m.Open>=390,"zapret test: the delay is the answer time on an open connection, opening is counted apart");
    }finally{web.Stop();}
    Check(Zapret.MeasureDiscord("http://127.0.0.1:"+((System.Net.IPEndPoint)web.LocalEndpoint).Port+"/",1).GetAwaiter().GetResult()==(0,0),"zapret test: no answer gives no delay");
   }

   // a stand-in for the upload server on this PC: one takes the whole file, one freezes after 16 KB like a blocked provider
   var l=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);l.Start();
   try{
    string url="http://127.0.0.1:"+((System.Net.IPEndPoint)l.LocalEndpoint).Port+"/upload";
    bool Send(int take){
     var serve=Task.Run(async()=>{using var c=await l.AcceptTcpClientAsync();var s=c.GetStream();var b=new byte[8192];int got=0;while(got<take){int n=await s.ReadAsync(b);if(n==0)return;got+=n;}
      if(take>=Zapret.UploadBytes){await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n"));await s.FlushAsync();}
      else await Task.Delay(3000);});
     bool ok=Zapret.ProbeUpload(url,System.Security.Authentication.SslProtocols.None,2).GetAwaiter().GetResult();serve.Wait(5000);return ok;
    }
    Check(Send(Zapret.UploadBytes),"zapret test: an upload that arrives whole counts");
    Check(!Send(16384),"zapret test: an upload that freezes half way does not count");
   }finally{l.Stop();}
  }
  static void RunSmoothTests(){
   Check(WebUiForm.PushWait(1000,900)==50&&WebUiForm.PushWait(1000,850)==0&&WebUiForm.PushWait(0,-150)==0,"window: a burst of updates waits for one, the first goes at once");

   const string on="{\"State\":\"Active\",\"Active\":true,\"ProfileName\":\"x\"}";
   Check(WebUiForm.BridgeReadback(true,on,out var a)&&a==on,"bridge on: the engine's own answer is the status, no second run");
   Check(WebUiForm.BridgeReadback(false,"{\"Result\":\"Restored\",\"Status\":{\"State\":\"Not configured\",\"Active\":false}}",out var b)&&b.Contains("Not configured"),"bridge off: the status inside the answer is used");
   foreach(var bad in new[]{"","not json","[]","{}","{\"Status\":null}","{\"Status\":\"x\"}",on})Check(!WebUiForm.BridgeReadback(false,bad,out _),"bridge off: an answer without a status is asked again: "+bad);
   Check(!WebUiForm.BridgeReadback(true,"{\"State\":\"Active\"}",out _),"bridge on: an answer that does not say active or not is asked again");

   Check(WebUiForm.RanOutOfTime(1460,"")&&WebUiForm.RanOutOfTime(1,"ELEVATION_TIMEOUT")&&WebUiForm.RanOutOfTime(1,"ENGINE_TIMEOUT")&&WebUiForm.RanOutOfTime(1,"RESTORE_UNCONFIRMED"),"bridge: out of time means look at the real state");
   Check(!WebUiForm.RanOutOfTime(1,"DNS_TIMEOUT")&&!WebUiForm.RanOutOfTime(1223,"UAC_CANCELLED")&&!WebUiForm.RanOutOfTime(1,null),"bridge: other failures stay failures");
   Check(!WebUiForm.FriendlyBridgeError("ELEVATION_TIMEOUT").Contains("cancelled")&&WebUiForm.FriendlyBridgeError("UAC_CANCELLED").Contains("cancelled"),"bridge: a slow PC is not reported as a cancelled prompt");

   ZapretTestTests();

   string dir=Path.Combine(Path.GetTempPath(),"aidns-log-"+Guid.NewGuid().ToString("N"));
   bool was=FileLog.Enabled;
   try{
    FileLog.FolderForTests=dir;FileLog.Enabled=true;FileLog.AddSecret("0123456789secretvalue");
    for(int i=0;i<500;i++)FileLog.Write("T","INFO","line "+i+(i==7?" 0123456789secretvalue":""));
    Parallel.For(0,4,_=>FileLog.Flush());
    var lines=File.ReadAllLines(FileLog.CurrentFile);
    Check(lines.Length==500&&lines.Select((l,i)=>l.Contains("line "+i)).All(x=>x),"log: every line once and in order");
    Check(!lines.Any(l=>l.Contains("secretvalue")),"log: secrets stay hidden");
    FileLog.Write("APP","CRASH","boom");
    Check(File.ReadAllText(FileLog.CurrentFile).Contains("boom"),"log: a crash is on disk at once");
   }finally{FileLog.Enabled=was;FileLog.FolderForTests=null;try{Directory.Delete(dir,true);}catch{}}
  }
 }
}
#endif
