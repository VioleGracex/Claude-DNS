using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  internal static int RunGamesOnly(){try{RunGamesTests();Console.WriteLine("GAMES_TESTS_PASS");return 0;}catch(Exception e){Console.WriteLine(e);Console.WriteLine("GAMES_TESTS_FAILED");return 1;}}

  static void RunGamesTests() {
   string dir=Path.Combine(Path.GetTempPath(),"aidns-games-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
   try{GamesFinder(dir);GamesHosts(dir);GamesRules();HostsPage(dir);SpeedPick();HostsMemory(dir);}finally{Directory.Delete(dir,true);}
  }
  static string Put(string root,string rel,int size=10){string p=Path.Combine(root,rel);Directory.CreateDirectory(Path.GetDirectoryName(p));File.WriteAllBytes(p,new byte[size]);return p;}

  static void HostsMemory(string dir) {
   string f=Path.Combine(dir,"hosts-status.json");long now=1_800_000_000_000;var a=("a.example","1.2.3.4");var b=("b.example","1.2.3.5");var c=("c.example","1.2.3.6");var all=new[]{a,b,c,a};
   var s=new HostsStatus(f);Check(s.Due(all,now,false,60).Count==3,"hosts status: with nothing known every line is checked once");
   s.Items["a.example 1.2.3.4"]=new(){ok=true,ms=48,at=now-60_000};s.Items["b.example 1.2.3.5"]=new(){ms=-1,note="No answer",at=now-HostsStatus.Fresh};s.Items["gone.example 9.9.9.9"]=new(){ok=true,at=now};s.Save(all,now);
   s=new HostsStatus(f);Check(s.Items.Count==2&&s.Items["A.example 1.2.3.4"].ms==48&&s.Items["b.example 1.2.3.5"].note=="No answer","hosts status: results survive a restart, removed lines are forgotten");
   Check(string.Join(",",s.Due(all,now,false,60).Select(x=>x.Host))=="c.example,b.example"&&s.Due(all,now,true,60).Count==3&&s.Due(all,now,true,1)[0]==c,"hosts status: only old results are refreshed, the oldest first");
   Check(s.Due(new[]{a},now-86_400_000,false,60).Count==1,"hosts status: a result from the future is checked again");
   File.WriteAllText(f,"{broken");Check(new HostsStatus(f).Items.Count==0,"hosts status: a broken file counts as nothing known");
  }
  static void SpeedPick() {
   var fs=new AppSettings();bool on=fs.AutoFlushDns;fs.AutoFlushDns=false;var back=System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(fs,Program.JsonOptions),Program.JsonOptions);
   Check(on&&!back.AutoFlushDns&&System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}",Program.JsonOptions).AutoFlushDns,"settings: automatic DNS flush is on by default, also for older settings, and stays off once switched off");
   GamePins.Candidate C(string ip,int ms,int kbs,bool t=false)=>new(){Ip=ip,Ok=true,Ms=ms,KBs=kbs,Tunnel=t};
   var l=new List<GamePins.Candidate>{C("1.1.1.1",10,300),C("1.1.1.2",40,2000),C("1.1.1.3",5,-1),C("1.1.1.4",1,9000,true)};
   Check(GamePins.Pick(l,"fast")=="1.1.1.2"&&GamePins.Sort(l)[0].Ip=="1.1.1.2","games: a download server is chosen by download speed, not by ping");
   Check(GamePins.KnownHosts("Epic Games Launcher","Epic").Count(h=>GamePins.SpeedFile(h)!="")==3&&GamePins.SpeedFile("auth.riotgames.com")=="","games: Epic's three download servers get a speed test");
   Check(Probing.SpeedAsync("127.0.0.1","claude.ai","/",10).GetAwaiter().GetResult()==-1,"speed test: a Claude name is never contacted");
  }
  static void HostsPage(string dir) {
   string p=Path.Combine(dir,"hosts-page"),t=Path.Combine(dir,"new.txt"),hist=Path.Combine(dir,"hist");
   string Try(byte[] next,string hash=null,string basedOn=null){File.WriteAllBytes(t,next);try{HostsFile.Save(p,t,hash??HostsFile.HashOf(next),basedOn??HostsFile.Read(p).Hash,hist);return "";}catch(Exception e){return e.Message;}}
   byte[] B(string s)=>new UTF8Encoding(false).GetBytes(s);
   Check(Try(B("1.2.3.4 a.example\r\n"))==""&&File.ReadAllText(p)=="1.2.3.4 a.example\r\n","hosts page: a missing file is created");
   byte[] was=File.ReadAllBytes(p);Check(Try(B("5.6.7.8 b.example # заметка\r\n"))==""&&HostsFile.Files(hist).Length==1&&File.ReadAllBytes(HostsFile.Files(hist)[0]).SequenceEqual(was),"hosts page: the version before a save is kept byte for byte");
   was=File.ReadAllBytes(p);
   Check(Try(B("x"),"00")!=""&&File.ReadAllBytes(p).SequenceEqual(was),"hosts page: text swapped on the way to the admin helper is refused");
   Check(Try(B("x"),null,"00")!=""&&File.ReadAllBytes(p).SequenceEqual(was),"hosts page: a file changed by another program is not overwritten");
   foreach(var bad in new[]{"1.2.3.4 claude.ai","1.2.3.4 ok.example api.anthropic.com","\t1.2.3.4\tCLAUDE.AI. # x","\uFEFF1.2.3.4 claude.ai"})Check(Try(B(bad+"\r\n"))!=""&&File.ReadAllBytes(p).SequenceEqual(was),"hosts page: refused: "+bad.Trim());
   Check(HostsFile.Refuse("1.2.3.4 claude.ai","1.2.3.4 claude.ai\n9.9.9.9 z.example")==null&&HostsFile.Refuse("1.2.3.4 claude.ai","")==null&&HostsFile.Refuse("1.2.3.4 claude.ai","1.2.3.5 claude.ai")!=null,"hosts page: an old Claude line may stay or go, not change");
   Check(HostsFile.Refuse("","# 1.2.3.4 claude.ai")==null,"hosts page: a switched off line is only a comment");
   File.WriteAllBytes(p,new byte[]{0xEF,0xBB,0xBF}.Concat(B("1.1.1.9 c.example\n")).ToArray());var s=HostsFile.Read(p);Check(s.Bom&&HostsFile.Encode(s.Text,s).SequenceEqual(s.Bytes),"hosts page: UTF-8 mark survives");
   File.WriteAllBytes(p,new byte[]{0x23,0xEF,0xF0,0x0A});s=HostsFile.Read(p);bool no=false;try{HostsFile.Encode("я",s);}catch(ArgumentException){no=true;}Check(!s.Utf8&&no&&HostsFile.Encode(s.Text,s).SequenceEqual(s.Bytes),"hosts page: an old code page survives byte for byte");
   File.SetAttributes(p,FileAttributes.ReadOnly);Check(Try(B("1.1.1.9 d.example\n"))==""&&(File.GetAttributes(p)&FileAttributes.ReadOnly)!=0,"hosts page: a read-only file is saved and stays read-only");File.SetAttributes(p,FileAttributes.Normal);
   for(int i=0;i<HostsFile.Keep+5;i++){File.WriteAllText(p,"# "+i);HostsFile.Remember(p,hist);HostsFile.Remember(p,hist);Thread.Sleep(3);}
   Check(HostsFile.Files(hist).Length==HostsFile.Keep&&File.ReadAllText(HostsFile.Files(hist)[0])=="# "+(HostsFile.Keep+4),"hosts page: the newest 20 versions are kept, no repeats");
  }
  static void GamesFinder(string dir) {
   string steam=Path.Combine(dir,"steam"),lib=Path.Combine(dir,"lib2");
   foreach(var d in new[]{steam,lib})Directory.CreateDirectory(Path.Combine(d,"steamapps"));
   File.WriteAllText(Path.Combine(steam,"steamapps","libraryfolders.vdf"),"\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\""+steam.Replace("\\","\\\\")+"\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\""+lib.Replace("\\","\\\\")+"\"\n\t}\n}");
   void App(string l,int id,string name,string inst,bool there=true){File.WriteAllText(Path.Combine(l,"steamapps",$"appmanifest_{id}.acf"),$"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{inst}\"\n}}");if(there)Put(l,$@"steamapps\common\{inst}\game.exe");}
   App(steam,1,"First Game","First");App(lib,2,"Second Game™","Second");App(lib,3,"Second Game","SecondCopy");App(steam,228980,"Steamworks Common Redistributables","Shared");App(steam,431960,"Wallpaper Engine","wp");App(steam,5,"Gone Game","Gone",false);
   var s=Games.Merge(Games.FromSteam(steam));
   Check(string.Join("|",s.Select(g=>g.Name))=="First Game|Second Game","games: Steam libraries on every drive, no tools, no duplicates, no removed games");
   string art=Put(steam,@"appcache\librarycache\1\abc123\library_capsule.jpg");
   Check(Games.FromSteam(steam).First(g=>g.Name=="First Game").Art==art&&Games.SteamArt(steam,"2","library_600x900.jpg")=="","games: Steam covers are found in any layout, none is fine");
   string man=Path.Combine(dir,"epic");Directory.CreateDirectory(man);string ep=Path.Combine(dir,"EpicGame");Put(ep,@"Bin\Run.exe");
   string E(string name,string cat)=>"{\"DisplayName\":\""+name+"\",\"InstallLocation\":\""+ep.Replace("\\","/")+"\",\"LaunchExecutable\":\"Bin/Run.exe\",\"AppCategories\":[\""+cat+"\"]}";
   File.WriteAllText(Path.Combine(man,"a.item"),E("Epic Game","games"));File.WriteAllText(Path.Combine(man,"b.item"),E("Unreal Plugin","plugins"));File.WriteAllText(Path.Combine(man,"c.item"),"{broken");
   var e=Games.FromEpic(man).ToList();
   Check(e.Count==1&&e[0].Name=="Epic Game"&&File.Exists(e[0].Exe),"games: Epic games only, plugins and broken records skipped");
   string rm=Path.Combine(dir,"riot"),rg=Path.Combine(dir,"VAL","live");Directory.CreateDirectory(rg);Directory.CreateDirectory(Path.Combine(rm,"valorant.live"));
   File.WriteAllText(Path.Combine(rm,"valorant.live","valorant.live.product_settings.yaml"),"patching_policy: \"manual\"\nproduct_install_full_path: \""+rg.Replace("\\","/")+"\"\n");
   Check(Games.FromRiot(rm).Single().Name=="VALORANT","games: Riot games found from their metadata");
   string ue=Path.Combine(dir,"Big Game");string ship=Put(ue,@"Proj\Binaries\Win64\Proj-Win64-Shipping.exe",9000);Put(ue,"BigGame.exe",500);Put(ue,@"Engine\Extras\Redist\en-us\UE4PrereqSetup_x64.exe",99999);Put(ue,"CrashReportClient.exe",99999);
   Check(Games.RootOf(ship)==ue&&Games.MainExe(ue)==ship,"games: Unreal game: right folder and program, no installer or crash reporter");
   var two=Games.Merge(new[]{new Games.Game{Name="Big Game",Source="Steam",Dir=ue},Games.FromExe(ship,"Windows")});
   Check(two.Count==1&&two[0].Source=="Steam"&&two[0].Exe==ship,"games: the same game from two sources is one entry");
   Check(!Games.Under(ue+"2",ue)&&Games.Under(ship,ue)&&!Games.Under(@"C:\x",@"C:\"),"games: folder match stops at the folder name");
   Check(Games.Manual(new[]{"Mine|"+ship,"Lost|C:\\nope\\x.exe","bad"}).Single().Name=="Mine","games: a game added by hand; a missing one is left out");
  }

  static void GamesHosts(string dir) {
   var one=new Dictionary<string,string>{["auth.riotgames.com"]="104.16.119.50"};
   var two=new Dictionary<string,string>(one){["eu.actual.battle.net"]="34.90.252.225"};
   var none=new Dictionary<string,string>();
   string bak=Path.Combine(dir,"bak");
   // Every shape a hosts file can have comes back byte for byte after pin, change and undo
   string big=string.Concat(Enumerable.Range(0,3000).Select(i=>$"0.0.0.0 ad{i}.example.com\r\n"));
   int n=0;
   foreach(var body in new[]{"","\r\n","127.0.0.1 localhost","127.0.0.1 localhost\r\n","127.0.0.1 localhost\n# last\n","# \u0420\u0443\u0441\u0441\u043a\u0438\u0439\r\n1.2.3.4 a.example # note\r\n\r\n","\t 1.1.1.1\ta b  c\r\n#x",big,"# CLAUDEDNS_ALT_HOSTS_BEGIN\r\n9.9.9.9 z.example\r\n# CLAUDEDNS_ALT_HOSTS_END\r\n"}) {
    string p=Path.Combine(dir,"hosts"+n++);byte[] was=Encoding.UTF8.GetBytes(body);if(n%2==0)was=new byte[]{0xEF,0xBB,0xBF}.Concat(was).ToArray();File.WriteAllBytes(p,was);
    GamePins.Write(p,one,bak);GamePins.Write(p,two,bak);
    if(GamePins.Current(p).Count!=2||GamePins.Entries(Encoding.Latin1.GetString(File.ReadAllBytes(p))).Count(x=>x.Host=="auth.riotgames.com")!=1)throw new Exception("FAIL pins missing or doubled in shape "+n);
    GamePins.Write(p,one,bak);if(GamePins.Current(p).Count!=1)throw new Exception("FAIL one removed pin stays in shape "+n);
    GamePins.Write(p,none,bak);if(!File.ReadAllBytes(p).SequenceEqual(was))throw new Exception("FAIL undo changed foreign text in shape "+n);
   }
   Check(true,"game hosts: pin, change, undo leaves "+n+" kinds of hosts file byte for byte as they were");
   string f=Path.Combine(dir,"etc","hosts");
   GamePins.Write(f,one,bak);Check(File.Exists(f)&&GamePins.Current(f)["auth.riotgames.com"]=="104.16.119.50","game hosts: a missing file is created");
   GamePins.Write(f,two,bak);GamePins.Write(f,none,bak);Check(!File.Exists(f),"game hosts: undo removes the file AI DNS created");
   GamePins.Write(f,one,bak);File.AppendAllText(f,"5.5.5.5 mine.example\r\n");GamePins.Write(f,none,bak);Check(File.ReadAllText(f)=="5.5.5.5 mine.example\r\n","game hosts: a line added later by someone else survives, and so does the file");
   File.WriteAllText(f,"5.5.5.5 AUTH.riotgames.com\r\n");bool refused=false;try{GamePins.Write(f,one,bak);}catch(InvalidOperationException){refused=true;}
   Check(refused&&File.ReadAllText(f)=="5.5.5.5 AUTH.riotgames.com\r\n","game hosts: someone else's line for the same name is not overridden");
   File.WriteAllText(f,"6.6.6.6 a.example\r\n");File.SetAttributes(f,FileAttributes.ReadOnly);GamePins.Write(f,one,bak);
   Check(GamePins.Current(f).Count==1&&(File.GetAttributes(f)&FileAttributes.ReadOnly)!=0,"game hosts: a read-only file is written and stays read-only");File.SetAttributes(f,FileAttributes.Normal);
   Check(File.ReadAllText(bak)=="6.6.6.6 a.example\r\n","game hosts: the file from before the first pin is kept as a copy");
   GamePins.Write(f,none,bak);File.WriteAllText(f,"x",Encoding.Unicode);refused=false;try{GamePins.Write(f,one,bak);}catch(InvalidOperationException){refused=true;}
   Check(refused&&!File.Exists(f+".aidns-new"),"game hosts: a UTF-16 file is refused; no scrap left behind");
   // a torn block (someone deleted the marker lines) is still taken out line by line
   string torn=GamePins.Compose("1.1.1.1 a.example\r\n",two).Replace("# AIDNS_GAMES_END\r\n","")+"2.2.2.2 b.example\r\n";
   Check(GamePins.Compose(torn,none)=="1.1.1.1 a.example\r\n2.2.2.2 b.example\r\n","game hosts: a damaged block never takes foreign lines with it");
  }

  static void GamesRules() {
   foreach(var h in Zapret.ClaudeHosts.Concat(new[]{"x.anthropic.com","api.claude.ai","gemini.google.com"}))if(GamePins.Refuse(h,"8.8.8.8")==null)throw new Exception("FAIL accepted "+h);
   Check(true,"game pins: no Claude or Bridge name can be pinned");
   foreach(var ip in new[]{"127.0.0.1","0.0.0.0","0.1.2.3","224.0.0.1","255.255.255.255","160.79.104.10","1.2.3","::1","1.2.3.4 x","",null})if(GamePins.Refuse("eu.battle.net",ip)==null)throw new Exception("FAIL accepted ip "+ip);
   Check(GamePins.Refuse("eu.battle.net","34.1.2.3")==null,"game pins: only real server addresses, never Claude's");
   var pins=new Dictionary<string,string>{["b.example.com"]="1.2.3.4",["a.example.com"]="5.6.7.8"};
   Check(GamePins.ToArg(GamePins.FromArg(GamePins.ToArg(pins)))=="a.example.com=5.6.7.8,b.example.com=1.2.3.4"&&GamePins.FromArg("-").Count==0,"game pins: the list reaches the admin helper unchanged");
   foreach(var bad in new[]{"","a.example.com","claude.ai=1.2.3.4","a.example.com=1.2.3.4\r\n9.9.9.9 x","a.example.com=160.79.104.10","a b=1.2.3.4"})Reject(()=>GamePins.FromArg(bad),"game pins: helper refuses '"+bad.Replace("\r\n","\\n")+"'");
   GamePins.Candidate C(string ip,int ms,bool ok,bool tun=false)=>new(){Ip=ip,Ms=ms,Ok=ok,Tunnel=tun};
   var l=new[]{C("1.0.0.1",50,true),C("1.0.0.2",5,false),C("1.0.0.3",20,true),C("1.0.0.4",3,true,true)};
   Check(GamePins.Pick(l,"fast")=="1.0.0.3"&&GamePins.Pick(l,"tunnel")=="1.0.0.4"&&GamePins.Pick(l.Where(x=>x.Tunnel),"fast")=="1.0.0.4"&&GamePins.Pick(l.Take(2),"tunnel")==""&&GamePins.Pick(l.Skip(1).Take(1),"fast")=="","game pins: fastest verified direct server; the tunnel when asked or when nothing else works; never an unverified one");
   foreach(var (name,src) in new[]{("League of Legends","Riot"),("VALORANT","Riot"),("Hearthstone","Battle.net"),("Rainbow Six","Windows"),("Genshin Impact","HoYoPlay"),("Rocket League","Epic"),("Minecraft Launcher","")}){var k=GamePins.KnownHosts(name,src);if(k.Length==0||k.Any(h=>GamePins.Refuse(h,"8.8.8.8")!=null))throw new Exception("FAIL known hosts of "+name);}
   Check(GamePins.KnownHosts("Hollow Knight","GOG").Length==0,"game pins: known servers for online games, none invented for the others");
  }

  // Not part of the gate: what is found on this PC and what real game names answer. Reads only; the hosts file is not touched.
  static string IconSize(Games.Game g){foreach(var f in new[]{g.Icon,g.Exe})if(f!="")try{using var i=System.Drawing.Icon.ExtractIcon(f,0,256);if(i!=null){using var b=i.ToBitmap();return b.Width+"px";}}catch(Exception e){return e.Message;}return "none";}
  internal static int GamesLive(string host) {
   var sw=System.Diagnostics.Stopwatch.StartNew();var l=Games.FindAll(null);
   foreach(var g in l)Console.WriteLine($"{g.Source,-10} {g.Name}  [{Path.GetFileName(g.Exe)}] {g.Dir}  hosts={GamePins.KnownHosts(g.Name,g.Source).Length} cover={g.Art!=""} hero={g.Hero!=""} icon={IconSize(g)}");
   Console.WriteLine($"{l.Count} games in {sw.ElapsedMilliseconds} ms");
   foreach(var h in host.Split(',')){sw.Restart();var c=Task.Run(()=>GamePins.TestAsync(h,CancellationToken.None)).GetAwaiter().GetResult();Console.WriteLine($"{h} ({sw.ElapsedMilliseconds} ms) fastest={GamePins.Pick(c,"fast")} tunnel={GamePins.Pick(c,"tunnel")}");foreach(var x in c)Console.WriteLine($"  {x.Ip,-16} ok={x.Ok} tunnel={x.Tunnel} {x.KBs}KBs {x.Ms} ms {x.Note} from {string.Join(", ",x.From)}");}
   return 0;
  }
 }
}
