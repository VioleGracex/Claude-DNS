using System;
using System.Collections.Generic;
using System.Linq;

namespace AntigravityGeminiDns {
 // Test and smoke source: values set in code, nothing read from the computer.
 public sealed class MemoryBrowserEnv:IBrowserEnv {
  readonly Dictionary<string,object> reg=new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase);
  readonly Dictionary<string,string> text=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  readonly HashSet<string> files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  public string LocalAppData=@"C:\Users\test\AppData\Local",AppData=@"C:\Users\test\AppData\Roaming";
  static string K(bool machine,string key,string name)=>(machine?"M|":"U|")+key.Trim('\\')+"|"+(name??"");
  public MemoryBrowserEnv SetReg(bool machine,string key,string name,object value){reg[K(machine,key,name)]=value;return this;}
  public MemoryBrowserEnv SetText(string path,string content){text[path]=content;files.Add(path);return this;}
  public MemoryBrowserEnv AddFile(string path){files.Add(path);return this;}
  public string RegString(bool machine,string subKey,string name)=>reg.TryGetValue(K(machine,subKey,name),out var v)?v as string:null;
  public int? RegDword(bool machine,string subKey,string name)=>reg.TryGetValue(K(machine,subKey,name),out var v)&&v is int i?i:(int?)null;
  public string[] RegSubKeys(bool machine,string subKey) {
   string prefix=(machine?"M|":"U|")+subKey.Trim('\\')+"\\";
   return reg.Keys.Where(k=>k.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).Select(k=>k.Substring(prefix.Length).Split('|')[0].Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
  }
  public string ReadText(string path)=>text.TryGetValue(path,out var t)?t:null;
  public bool FileExists(string path)=>files.Contains(path);
  public string Dir(string which)=>which=="AppData"?AppData:LocalAppData;
 }

}
