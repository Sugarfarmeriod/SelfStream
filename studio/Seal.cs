using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using P=System.IntPtr;

// Windows CNG AES-256-GCM, 96-bit random nonce, full 128-bit tag.
internal static class Seal {
    [StructLayout(LayoutKind.Sequential)] struct Auth {
        public int size,version;public P nonce;public int n;public P aad;public int a;
        public P tag;public int t;public P mac;public int m,used;public ulong data;public int flags;
    }
    [DllImport("bcrypt.dll",CharSet=CharSet.Unicode)]static extern int BCryptOpenAlgorithmProvider(out P h,string id,string provider,int flags);
    [DllImport("bcrypt.dll",CharSet=CharSet.Unicode)]static extern int BCryptSetProperty(P h,string name,byte[] value,int len,int flags);
    [DllImport("bcrypt.dll")]static extern int BCryptGenerateSymmetricKey(P h,out P k,P obj,int size,byte[] key,int length,int flags);
    [DllImport("bcrypt.dll")]static extern int BCryptEncrypt(P h,byte[] input,int len,ref Auth auth,P iv,int ivlen,byte[] output,int size,out int written,int flags);
    [DllImport("bcrypt.dll")]static extern int BCryptDecrypt(P h,byte[] input,int len,ref Auth auth,P iv,int ivlen,byte[] output,int size,out int written,int flags);
    [DllImport("bcrypt.dll")]static extern int BCryptDestroyKey(P h);
    [DllImport("bcrypt.dll")]static extern int BCryptCloseAlgorithmProvider(P h,int flags);
    static void Check(int status){if(status!=0)throw new CryptographicException("认证加密失败");}
    internal static byte[] Random(int n){var b=new byte[n];using(var r=RandomNumberGenerator.Create())r.GetBytes(b);return b;}
    internal static byte[] Key(string invite){
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SelfStreamPortable");
        var path=Path.Combine(dir,"private-v1.dpapi");
        using(var mutex=new System.Threading.Mutex(false,@"Local\SelfStreamPortable.Seal")){
            if(!mutex.WaitOne(4000))throw new IOException();
            try{
                if(!File.Exists(path)){
                    File.WriteAllBytes(path+".new",ProtectedData.Protect(Random(32),null,DataProtectionScope.CurrentUser));
                    File.Move(path+".new",path);
                }
                using(var h=new HMACSHA256(ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser)))
                    return h.ComputeHash(Encoding.UTF8.GetBytes("SelfStream/v1/"+invite));
            }finally{mutex.ReleaseMutex();}
        }
    }
    internal static string Fragment(string invite){
        return Convert.ToBase64String(Key(invite)).TrimEnd('=').Replace('+','-').Replace('/','_');
    }
    internal static unsafe byte[] Box(byte[] key,string label,byte[] data,bool open=false){
        if(key.Length!=32||data.Length<1||(open&&data.Length<29))throw new CryptographicException();
        var nonce=open?data.Take(12).ToArray():Random(12);
        var tag=open?data.Skip(data.Length-16).ToArray():new byte[16];
        var aad=Encoding.UTF8.GetBytes("SelfStream/v1/"+label);
        var input=open?data.Skip(12).Take(data.Length-28).ToArray():data;
        var result=new byte[input.Length];
        P alg=P.Zero,k=P.Zero;
        try{
            Check(BCryptOpenAlgorithmProvider(out alg,"AES",null,0));
            var mode=Encoding.Unicode.GetBytes("ChainingModeGCM\0");
            Check(BCryptSetProperty(alg,"ChainingMode",mode,mode.Length,0));
            Check(BCryptGenerateSymmetricKey(alg,out k,P.Zero,0,key,key.Length,0));
            fixed(byte* n=nonce,a=aad,t=tag){
                var auth=new Auth{size=Marshal.SizeOf(typeof(Auth)),version=1,nonce=(P)n,n=12,aad=(P)a,a=aad.Length,tag=(P)t,t=16};
                int count;
                Check(open?BCryptDecrypt(k,input,input.Length,ref auth,P.Zero,0,result,result.Length,out count,0):
                    BCryptEncrypt(k,input,input.Length,ref auth,P.Zero,0,result,result.Length,out count,0));
                if(count!=input.Length)throw new CryptographicException();
            }
            if(open)return result;
            var packet=new byte[result.Length+28];
            nonce.CopyTo(packet,0);result.CopyTo(packet,12);tag.CopyTo(packet,12+result.Length);
            return packet;
        }finally{if(k!=P.Zero)BCryptDestroyKey(k);if(alg!=P.Zero)BCryptCloseAlgorithmProvider(alg,0);}
    }
}
