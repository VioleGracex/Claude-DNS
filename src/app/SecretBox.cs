using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AntigravityGeminiDns {
 // Windows DPAPI for this user: a secret in settings.json is unreadable to other accounts and on other PCs.
 // An empty value stays empty; a value that cannot be decrypted (copied from another PC or user) reads as empty, so it is regenerated.
 internal static class SecretBox {
  [StructLayout(LayoutKind.Sequential)] struct Blob { public int Size; public IntPtr Data; }
  [DllImport("crypt32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool CryptProtectData(ref Blob input,string description,IntPtr entropy,IntPtr reserved,IntPtr prompt,int flags,out Blob output);
  [DllImport("crypt32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool CryptUnprotectData(ref Blob input,IntPtr description,IntPtr entropy,IntPtr reserved,IntPtr prompt,int flags,out Blob output);
  [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr mem);
  const int UiForbidden=0x1;
  static byte[] Call(byte[] data,bool protect){
   var input=new Blob{Size=data.Length,Data=Marshal.AllocHGlobal(Math.Max(1,data.Length))};
   try{
    Marshal.Copy(data,0,input.Data,data.Length);
    bool ok=protect?CryptProtectData(ref input,"AI DNS",IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,UiForbidden,out var output):CryptUnprotectData(ref input,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,UiForbidden,out output);
    if(!ok)return null;
    try{var bytes=new byte[output.Size];Marshal.Copy(output.Data,bytes,0,output.Size);return bytes;}finally{LocalFree(output.Data);}
   }finally{Marshal.FreeHGlobal(input.Data);}
  }
  public static string Protect(string plain){
   if(string.IsNullOrEmpty(plain))return "";
   var b=Call(Encoding.UTF8.GetBytes(plain),true);return b==null?"":"dpapi:"+Convert.ToBase64String(b);
  }
  public static string Unprotect(string stored){
   if(string.IsNullOrEmpty(stored)||!stored.StartsWith("dpapi:",StringComparison.Ordinal))return "";
   try{var b=Call(Convert.FromBase64String(stored.Substring(6)),false);return b==null?"":Encoding.UTF8.GetString(b);}catch{return "";}
  }
 }
}
