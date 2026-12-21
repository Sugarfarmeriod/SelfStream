using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// Connect to the same private addresses as the authenticated SSH session.
// Keep the public DNS name for SNI, certificate validation, Host and Origin.
internal static class Lan {
    static IPAddress Private(string value){
        var ip=IPAddress.Parse(value);
        var a=ip.GetAddressBytes();
        if(a.Length!=4||!(a[0]==10||a[0]==192&&a[1]==168||a[0]==172&&a[1]>=16&&a[1]<=31))
            throw new IOException("服务器 不是局域网地址");
        return ip;
    }
    internal static async Task<WebSocket> Open(string path,CancellationToken ct){
        var origin=new Uri(Room.Origin);
#if STAGE
        var src=IPAddress.Loopback;var dst=IPAddress.Loopback;
#else
        var pair=await Task.Run(()=>Room.LanPair(),ct);
        var src=Private(pair[0]);var dst=Private(pair[2]);
#endif
        var tcp=new TcpClient(new IPEndPoint(src,0)){NoDelay=true};
        try{
            using(ct.Register(()=>tcp.Close())){
                await tcp.ConnectAsync(dst,origin.Port);
                var tls=new SslStream(tcp.GetStream(),false);
                await tls.AuthenticateAsClientAsync(origin.Host,null,SslProtocols.Tls12,false);
                var nonce=Convert.ToBase64String(Seal.Random(16));
                var headers="GET "+path+" HTTP/1.1\r\nHost: "+origin.Authority+"\r\nOrigin: "+Room.Origin+
                    "\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: "+nonce+"\r\nSec-WebSocket-Version: 13\r\n\r\n";
                var bytes=Encoding.ASCII.GetBytes(headers);
                await tls.WriteAsync(bytes,0,bytes.Length,ct);
                // Never consume bytes belonging to the first WebSocket frame.
                var response=new byte[8192];int n=0;
                while(true){
                    if(n==response.Length||await tls.ReadAsync(response,n,1,ct)!=1)throw new IOException();
                    n++;
                    if(n>=4&&response[n-4]==13&&response[n-3]==10&&response[n-2]==13&&response[n-1]==10)break;
                }
                var lines=Encoding.ASCII.GetString(response,0,n).Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries);
                if(!lines[0].StartsWith("HTTP/1.1 101 "))throw new IOException("局域网握手失败");
                string accept;
                using(var sha=SHA1.Create())accept=Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(nonce+"258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                bool key=false,upgrade=false,connection=false;
                foreach(string line in lines){
                    int i=line.IndexOf(':');if(i<1)continue;
                    string name=line.Substring(0,i).ToLowerInvariant(),value=line.Substring(i+1).Trim();
                    if(name=="sec-websocket-accept")key=value==accept;
                    if(name=="upgrade")upgrade=value.ToLowerInvariant()=="websocket";
                    if(name=="connection")connection=value.ToLowerInvariant()=="upgrade";
                }
                if(!key||!upgrade||!connection)throw new IOException("无效握手");
                return WebSocket.CreateClientWebSocket(tls,null,16384,16384,TimeSpan.FromSeconds(10),false,WebSocket.CreateClientBuffer(16384,16384));
            }
        }catch{tcp.Close();throw;}
    }
}
