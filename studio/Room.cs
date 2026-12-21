using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Text.RegularExpressions;

internal sealed class PeerInfo {
    internal string Id,Name,ClientId,Device;
    internal bool Preview;
}
internal sealed class ChatEntry {
    internal string Name,Body,ClientId,Device;
    internal bool Host,Replay,Preview,ReactionCopy,Quiet;
    internal long Ts;
    internal double FxX=.8,FxY=.65;
}
internal sealed class PingEvent {
    internal double X,Y;
    internal string Tint,Kind,Name,ClientId,Device,Icon;
    internal bool Quiet;
    internal bool Host,Preview;
}
internal sealed class Room:IDisposable {
    internal static readonly string Origin,Alias;
    static Room(){
        string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SelfStreamPortable","connection.json");
        var config=new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(path));
        Origin=config["origin"];Alias=config["alias"];
        Uri web=new Uri(Origin);
        if(!Regex.IsMatch(Alias,@"^[a-zA-Z0-9][a-zA-Z0-9_-]{0,48}$")||web.Scheme!="https"||web.UserInfo!=""||
           Origin!=web.GetLeftPart(UriPartial.Authority))
            throw new InvalidDataException();
    }
    internal Action<string> State;
    internal Action<int> Count;
    internal Action<List<PeerInfo>> Peers;
    internal Action<string,string,bool,bool,long> Message=null;
    internal Action<ChatEntry> OnMessage=null;
    internal Action<PingEvent> OnPing=null;
    internal Action Reset;
    internal bool Online;
    byte[] secret;
    readonly CancellationTokenSource cancel=new CancellationTokenSource();
    WebSocket socket;
    internal static string[] LanPair(){return Ssh("echo $SSH_CONNECTION").Split(' ');}
    readonly JavaScriptSerializer json=new JavaScriptSerializer();
    static string Ssh(string command,string input=null){
        var ssh=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"OpenSSH","ssh.exe");
        var args="-o BatchMode=yes -o StrictHostKeyChecking=yes -o ConnectTimeout=6 -o ForwardAgent=no "+Alias+" "+command;
        using(var p=Process.Start(new ProcessStartInfo(ssh,args){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=input!=null,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Environment.SystemDirectory})){
            var result=p.StandardOutput.ReadToEndAsync();
            var errors=p.StandardError.ReadToEndAsync();
            if(input!=null){p.StandardInput.WriteLine(input);p.StandardInput.Close();}
            if(!p.WaitForExit(input==null?16000:65000)){p.Kill();throw new TimeoutException();}
            if(p.ExitCode!=0)throw new InvalidOperationException();
            errors.GetAwaiter().GetResult();return result.GetAwaiter().GetResult().Trim();
        }
    }
    internal static void Ensure(){Token();}
    internal static string Token(){
        var key=Ssh("cat selfstream-portable/invite");
        if(!Regex.IsMatch(key,@"^[a-zA-Z0-9_-]{32}$"))throw new InvalidDataException();
        return key;
    }
    internal static string Invite(){
        var key=Token();
        return Origin+"/private#"+key+"."+Seal.Fragment(key);
    }
    internal static string PreviewInvite(){
        var key=Token();
        return Origin+"/private?preview#"+key+"."+Seal.Fragment(key);
    }
    internal static string Ticket(){
        return Ssh("python3 selfstream-portable/ticket.py");
    }
    async Task Write(string payload){
        var data=Encoding.UTF8.GetBytes(payload);
        await socket.SendAsync(new ArraySegment<byte>(data),WebSocketMessageType.Text,true,cancel.Token);
    }
    internal async Task Send(string text){
        if(!Online)throw new InvalidOperationException();
        var bytes=Encoding.UTF8.GetBytes(json.Serialize(new {body=text}));
        await Write(json.Serialize(new {box=Convert.ToBase64String(Seal.Box(secret,"host",bytes))}));
    }
    internal async Task Connect(){
        System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
        bool checkedServer=false;
        while(!cancel.IsCancellationRequested){
            try{
                if(!checkedServer){await Task.Run((Action)Ensure);checkedServer=true;}
                secret=await Task.Run(()=>Seal.Key(Token()));
                string ticket=await Task.Run(()=>Ticket());
                if(!Regex.IsMatch(ticket,@"^host\.\d{10}\.[a-f0-9]{32}\.[a-f0-9]{64}$"))throw new InvalidDataException();
                using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token)){
                    timeout.CancelAfter(11000);
                    socket=await Lan.Open("/secure",timeout.Token);
                }
                using(socket){
                    await Write(ticket);
                    var buf=new byte[32768];
                    while(!cancel.IsCancellationRequested){
                        int length=0;
                        WebSocketReceiveResult part;
                        do{
                            if(length>=buf.Length)throw new InvalidDataException();
                            part=await socket.ReceiveAsync(new ArraySegment<byte>(buf,length,buf.Length-length),cancel.Token);
                            if(part.MessageType!=WebSocketMessageType.Text)throw new IOException();
                            length+=part.Count;
                        }while(!part.EndOfMessage);
                        var d=json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(buf,0,length));
                        if(d.ContainsKey("sid")){
                            if(!Object.Equals(d["host"],true))throw new InvalidDataException();
                            Reset();Online=true;State("主播已验证  ·  端到端加密");
                        }else if(Online&&d.ContainsKey("count")){
                            Count(Convert.ToInt32(d["count"]));
                            if(Peers!=null){
                                var roster=new List<PeerInfo>();
                                if(d.ContainsKey("peers")&&d["peers"] is System.Collections.IEnumerable){
                                    foreach(object item in (System.Collections.IEnumerable)d["peers"]){
                                        var row=item as Dictionary<string,object>;
                                        if(row==null)continue;
                                        string pid=row.ContainsKey("id")&&row["id"]!=null?row["id"].ToString():"";
                                        var info=new PeerInfo{Id=pid,Name="观众"+(pid.Length>=4?pid.Substring(0,4).ToUpperInvariant():"")};
                                        string rawProfile=row.ContainsKey("profile")?row["profile"] as string:null;
                                        if(!String.IsNullOrEmpty(rawProfile)){
                                            try{
                                                var p=json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(Seal.Box(secret,"peer",Convert.FromBase64String(rawProfile),true)));
                                                string pn=Clean(p.ContainsKey("name")?p["name"] as string:"",24);
                                                bool pv=p.ContainsKey("preview")&&Object.Equals(p["preview"],true);
                                                if(pn.Length>0&&!pn.Contains("主播"))info.Name=pn;
                                                else if(pv)info.Name="自测预览";
                                                info.ClientId=Clean(p.ContainsKey("cid")?p["cid"] as string:"",8);
                                                info.Device=Clean(p.ContainsKey("dev")?p["dev"] as string:"",20);
                                                info.Preview=pv;
                                            }catch{}
                                        }
                                        roster.Add(info);
                                    }
                                }
                                Peers(roster);
                            }
                        }
                        else if(Online&&d.ContainsKey("box")){
                            try{
                                bool host=Object.Equals(d["host"],true);
                                var msg=json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(Seal.Box(secret,host?"host":"guest",Convert.FromBase64String((string)d["box"]),true)));
                                bool preview=!host&&msg.ContainsKey("preview")&&Object.Equals(msg["preview"],true);
                                string rawName=msg.ContainsKey("name")&&msg["name"]!=null?msg["name"].ToString():"";
                                string name=host?"主播":Clean(rawName,24);
                                if(!host&&(name.Length==0||name.Contains("主播")))name=preview?"自测预览":"好友";
                                string cid=host?"":Clean(msg.ContainsKey("cid")&&msg["cid"]!=null?msg["cid"].ToString():"",8);
                                string dev=host?"":Clean(msg.ContainsKey("dev")&&msg["dev"]!=null?msg["dev"].ToString():"",20);
                                string rawBody=msg.ContainsKey("body")&&msg["body"]!=null?msg["body"].ToString():"";
                                string body=Regex.Replace(rawBody,@"[\p{Cc}\p{Cf}]"," ");
                                if(body.Length<=360){
                                    long ts=Convert.ToInt64(d["ts"]);
                                    bool replay=d.ContainsKey("replay");
                                    if(Message!=null)Message(name,body,host,replay,ts);
                                    object fxX,fxY;
                                    bool positioned=msg.TryGetValue("fxX",out fxX)&msg.TryGetValue("fxY",out fxY);
                                    positioned=positioned&&fxX is int&&fxY is int&&(int)fxX>=0&&(int)fxX<=10000&&(int)fxY>=0&&(int)fxY<=10000;
                                    if(OnMessage!=null)OnMessage(new ChatEntry{Quiet=msg.ContainsKey("quiet")&&Object.Equals(msg["quiet"],true),ReactionCopy=msg.ContainsKey("reactionCopy")&&Object.Equals(msg["reactionCopy"],true),FxX=positioned?(int)fxX/10000.0:.8,FxY=positioned?(int)fxY/10000.0:.65,Name=name,Body=body,ClientId=cid,Device=dev,Host=host,Replay=replay,Preview=preview,Ts=ts});
                                }
                            }catch{State("有消息未通过解密验证");}
                        }
                        else if(Online&&d.ContainsKey("ping")&&OnPing!=null){
                            try{
                                bool host=Object.Equals(d["host"],true);
                                var p=json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(Seal.Box(secret,"ping",Convert.FromBase64String((string)d["ping"]),true)));
                                double x=Convert.ToDouble(p["x"]),y=Convert.ToDouble(p["y"]);
                                if(!double.IsNaN(x)&&!double.IsNaN(y)&&x>=0&&x<=1&&y>=0&&y<=1){
                                    bool preview=!host&&p.ContainsKey("preview")&&Object.Equals(p["preview"],true);
                                    if(p.ContainsKey("kind")&&Object.Equals(p["kind"],"reaction")){
                                        if(p.ContainsKey("icon"))OnPing(new PingEvent{Kind="reaction",Quiet=p.ContainsKey("quiet")&&Object.Equals(p["quiet"],true),Icon=p["icon"] as string,X=x,Y=y,Host=host,Preview=preview});
                                        continue;
                                    }
                                    string kind=p.ContainsKey("kind")&&p["kind"]!=null&&p["kind"].ToString()=="alert"?"alert":"look";
                                    string name=host?"主播":Clean(p.ContainsKey("name")&&p["name"]!=null?p["name"].ToString():"",20);
                                    if(!host&&(name.Length==0||name.Contains("主播")))name=preview?"自测预览":"好友";
                                    string cid=host?"":Clean(p.ContainsKey("cid")&&p["cid"]!=null?p["cid"].ToString():"",8);
                                    string dev=host?"":Clean(p.ContainsKey("dev")&&p["dev"]!=null?p["dev"].ToString():"",20);
                                    string tint=p.ContainsKey("color")?p["color"] as string:null;
                                    if(tint==null||!Regex.IsMatch(tint,@"\A#(?:82F0FF|FF587A|65FFA2|BD91FF|FF914F|FF84DC)\z"))tint="#82F0FF";
                                    OnPing(new PingEvent{Quiet=p.ContainsKey("quiet")&&Object.Equals(p["quiet"],true),Tint=tint,X=x,Y=y,Kind=kind,Name=name,ClientId=cid,Device=dev,Host=host,Preview=preview});
                                }
                            }catch{}
                        }
                        else if(d.ContainsKey("notice"))State((string)d["notice"]);
                    }
                }
            }catch(Exception){
                Online=false;
                if(cancel.IsCancellationRequested)return;
                State(checkedServer?"局域网连接中断 · 检查 服务器 SSH 与证书":"正在等待旧直播停止或服务更新");
            }
            await Task.Delay(4500);
        }
    }
    static string Clean(string s,int max){
        if(String.IsNullOrEmpty(s))return "";
        s=Regex.Replace(s,@"[\p{C}]","").Trim();
        return s.Length>max?s.Substring(0,max):s;
    }
    public void Dispose(){cancel.Cancel();if(socket!=null)socket.Dispose();}
}
