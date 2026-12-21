using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

internal sealed class Cast:IDisposable {
    readonly CancellationTokenSource cancel=new CancellationTokenSource();
    WebSocket ws;
    readonly string tier;
    Process ff;
    internal volatile bool Failed,Ready;
    internal string Local;
    internal Cast(string tier="high"){this.tier=String.IsNullOrEmpty(tier)?"high":tier;}
    internal void Begin(){
        var portFinder=new TcpListener(IPAddress.Loopback,0);
        portFinder.Start();
        int port=((IPEndPoint)portFinder.LocalEndpoint).Port;
        portFinder.Stop();
        Local="rtmp://127.0.0.1:"+port+"/live";
        var path=Environment.GetEnvironmentVariable("SELFSTREAM_FFMPEG");
        if(!File.Exists(path))throw new InvalidOperationException("缺少本机 FFmpeg，已禁止明文推流");
        var args="-nostdin -hide_banner -loglevel error -fflags +flush_packets -flags low_delay -listen 1 -timeout 10 -probesize 500000 -analyzeduration 300000 -i "+Local+"/stream -map 0:v:0 -map 0:a:0 -c copy -movflags +frag_keyframe+empty_moov+default_base_moof -frag_duration 30000 -flush_packets 1 -f mp4 pipe:1";
        ff=Process.Start(new ProcessStartInfo(path,args){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true});
        ff.BeginErrorReadLine();
        var timer=Stopwatch.StartNew();
        while(!System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(x=>x.Address.Equals(IPAddress.Loopback)&&x.Port==port)){
            if(ff.HasExited||timer.ElapsedMilliseconds>2500)throw new InvalidOperationException("本地加密桥未启动，未推流");
            Thread.Sleep(20);
        }
        Task.Run((Func<Task>)Pump);
    }
    static byte[] Read(Stream s,int count){
        var data=new byte[count];int n=0;
        while(n<count){int m=s.Read(data,n,count-n);if(m==0)throw new EndOfStreamException();n+=m;}
        return data;
    }
    async Task Pump(){
        try{
            var ticket=Room.Ticket();
            var key=Seal.Key(Room.Token());
            using(var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token)){
                limit.CancelAfter(9000);
                var path=tier=="high"?"/cast":"/cast?tier="+tier;
                ws=await Lan.Open(path,limit.Token);
                await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(ticket)),WebSocketMessageType.Text,true,limit.Token);
                var ack=new byte[8];var reply=await ws.ReceiveAsync(new ArraySegment<byte>(ack),limit.Token);
                if(reply.Count!=2||ack[0]!=79||ack[1]!=75)throw new IOException();
            }
            var stream=ff.StandardOutput.BaseStream;
            var group=new MemoryStream();
            string epoch=BitConverter.ToString(Seal.Random(16)).Replace("-","");
            uint seq=0;
            while(!cancel.IsCancellationRequested){
                var header=Read(stream,8);
                int size=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(header,0));
                if(size<8||group.Length+size>8000000)throw new IOException();
                string kind=Encoding.ASCII.GetString(header,4,4);
                group.Write(header,0,8);group.Write(Read(stream,size-8),0,size-8);
                if(kind!="moov"&&kind!="mdat")continue;
                if((seq==0)!=(kind=="moov"))throw new IOException();
                var prefix=Encoding.ASCII.GetBytes(epoch+seq.ToString("X8"));
                var encrypted=Seal.Box(key,"media/"+Encoding.ASCII.GetString(prefix),group.ToArray());
                var packet=new byte[prefix.Length+encrypted.Length];prefix.CopyTo(packet,0);encrypted.CopyTo(packet,40);
                group.SetLength(0);seq++;
                using(var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token)){
                    limit.CancelAfter(5000);
                    await ws.SendAsync(new ArraySegment<byte>(packet),WebSocketMessageType.Binary,true,limit.Token);
                }
                if(seq>=2)Ready=true;
            }
        }catch{if(!cancel.IsCancellationRequested)Failed=true;}
        finally{if(ws!=null)ws.Dispose();Kill();}
    }
    void Kill(){try{if(ff!=null&&!ff.HasExited)ff.Kill();}catch{}}
    public void Dispose(){cancel.Cancel();Kill();if(ws!=null)ws.Dispose();}
}
