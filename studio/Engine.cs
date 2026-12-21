using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using P=System.IntPtr;

[ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDevices {
    void EnumAudioEndpoints(int flow,int mask,out P list);
    void GetDefaultAudioEndpoint(int flow,int role,out IEndpoint endpoint);
}
[ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IEndpoint {
    void Activate(ref Guid iid,int cls,P args,out P result);
    void OpenPropertyStore(int mode,out P store);
    void GetId([MarshalAs(UnmanagedType.LPWStr)]out string id);
}
internal sealed class Choice {
    internal bool Window;
    internal string Id,Name,Title;
    internal P Handle;
    internal uint Pid;
    public override string ToString(){return Name;}
    internal bool Matches(bool followTitle=false){
        if(!Window)return true;
        uint pid;
        if(!Native.IsWindow(Handle)||!Native.IsWindowVisible(Handle)||Native.IsIconic(Handle)
           ||Native.GetWindowThreadProcessId(Handle,out pid)==0||pid!=Pid)return false;
        var text=new StringBuilder(4096);
        Native.GetWindowText(Handle,text,text.Capacity);
        return followTitle||text.ToString()==Title;
    }
}
internal sealed class QualityPreset {
    internal string Id,Label,Short;
    internal int Width,Height,Kbps;
    public override string ToString(){return Label;}
}
internal sealed class Engine:IDisposable {
    internal static readonly QualityPreset[] Presets=new[]{
        new QualityPreset{Id="720p35",Label="720p 60 · 3.5M",Short="720p60 · 3.5M",Width=1280,Height=720,Kbps=3500},
        new QualityPreset{Id="1080p5",Label="1080p 60 · 5M",Short="1080p60 · 5M",Width=1920,Height=1080,Kbps=5000},
        new QualityPreset{Id="1080p6",Label="1080p 60 · 6M（推荐）",Short="1080p60 · 6M",Width=1920,Height=1080,Kbps=6000},
        new QualityPreset{Id="1080p9",Label="1080p 60 · 9M",Short="1080p60 · 9M",Width=1920,Height=1080,Kbps=9000},
        new QualityPreset{Id="1440p12",Label="2K 1440p 60 · 12M",Short="2K60 · 12M",Width=2560,Height=1440,Kbps=12000},
        new QualityPreset{Id="1440p16",Label="2K 1440p 60 · 16M",Short="2K60 · 16M",Width=2560,Height=1440,Kbps=16000}
    };
    readonly P zero=P.Zero;
    internal P item; internal P display,scene,source,audio,output,videoEnc,audioEnc,service;
    Native.Draw draw;
    bool initialized;
    internal string Version;
    internal volatile int VideoW=1920,VideoH=1080;
    internal int VideoKbps=6000;
    internal Choice Current;
    internal bool Ready {get{return source!=zero&&Native.obs_source_get_width(source)>0&&Native.obs_source_get_height(source)>0;}}
    internal bool Active {get{return output!=zero&&Native.obs_output_active(output)!=0;}}
    internal bool Retrying {get{return output!=zero&&Native.obs_output_reconnecting(output)!=0;}}
    internal int Frames {get{return output==zero?0:Native.obs_output_get_total_frames(output);}}
    internal int Dropped {get{return output==zero?0:Native.obs_output_get_frames_dropped(output);}}
    internal ulong Bytes {get{return output==zero?0:Native.obs_output_get_total_bytes(output);}}

    static P Need(P p,string message){if(p==P.Zero)throw new InvalidOperationException(message);return p;}
    internal static string Root(){
        using(var key=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\OBS Studio")){
            string path=key==null?null:key.GetValue("") as string;
            if(!String.IsNullOrWhiteSpace(path)&&File.Exists(Path.Combine(path,"bin","64bit","obs.dll")))return path;
        }
        string common=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"obs-studio");
        if(File.Exists(Path.Combine(common,"bin","64bit","obs.dll")))return common;
        throw new InvalidOperationException("未找到安装的 OBS Studio 33。");
    }
    internal void Init(){
        var bin=Path.Combine(Root(),"bin","64bit");
        if(!Native.SetDefaultDllDirectories(0xC00)||Native.AddDllDirectory(bin)==zero)throw new InvalidOperationException("无法加载 OBS 目录");
        Directory.SetCurrentDirectory(bin);
        Version=Native.Text(Native.obs_get_version_string());
        if(!Version.StartsWith("33."))throw new InvalidOperationException("目前仅支持 OBS Studio 33.x");
        string config=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SelfStreamPortable","modules");
        Directory.CreateDirectory(config);
        if(Native.obs_startup("zh-CN",Native.Utf(config),zero)==0)throw new InvalidOperationException("OBS 初始化失败");
        initialized=true;
        var a=new Native.Audio{hz=48000,layout=2};
        if(Native.obs_reset_audio(ref a)==0)throw new InvalidOperationException("音频引擎无法初始化");
        ResetVideo(VideoW,VideoH);
        foreach(var id in new[]{"win-wasapi","win-capture","obs-ffmpeg","obs-outputs","rtmp-services"}){
            P module;
            var root="../../core/"+id+"/";
            int code=Native.obs_open_module(out module,root+id+".dll",root+"data");
            if(code!=0||Native.obs_init_module(module)==0)throw new InvalidOperationException("无法加载 OBS 模块 "+id+" ("+code+")");
        }
        Native.obs_post_load_modules();
    }
    void ResetVideo(int w,int h){
        var v=new Native.Video{module=Marshal.StringToHGlobalAnsi("libobs-d3d11"),fps=60,den=1,baseW=w,baseH=h,outW=w,outH=h,format=2,gpu=1,color=2,range=1,scale=4};
        int status=Native.obs_reset_video(ref v);
        Marshal.FreeHGlobal(v.module);
        if(status!=0)throw new InvalidOperationException("D3D11 初始化失败 "+status);
        Native.obs_set_video_levels(203f,1000f);
        VideoW=w;VideoH=h;
    }
    internal void SetQuality(int w,int h,int kbps){
        if(Active)throw new InvalidOperationException("请先停播");
        VideoKbps=kbps;
        if(!initialized){VideoW=w;VideoH=h;return;}
        if(VideoW==w&&VideoH==h)return;
        ResetVideo(w,h);
        if(item!=zero){
            var bounds=new Native.Size{x=VideoW,y=VideoH};
            Native.obs_sceneitem_set_bounds(item,ref bounds);
        }
    }
    internal void Preview(P hwnd,int w,int h){
        var d=new Native.Display{hwnd=hwnd,w=w,h=h,num=1,format=5};
        display=Need(Native.obs_display_create(ref d,0xff17120f),"预览设备初始化失败");
        draw=delegate(P p,uint width,uint height){Native.gs_ortho(0,VideoW,0,VideoH,-100,100);Native.obs_render_main_texture();};
        Native.obs_display_add_draw_callback(display,draw,zero);
    }
    internal void Resize(int w,int h){if(display!=zero&&w>0&&h>0)Native.obs_display_resize(display,(uint)w,(uint)h);}
    static string TypeId(bool window){return window?"window_capture":"monitor_capture";}
    static string Decode(string str){return str.Replace("#3A",":").Replace("#22","#");}
    internal List<Choice> List(bool window){
        var result=new List<Choice>();
        P props=Need(Native.obs_get_source_properties(TypeId(window)),"找不到采集组件");
        try{
            P prop=Need(Native.obs_properties_get(props,window?"window":"monitor_id"),"无法枚举采集来源");
            for(long i=0;i<Native.obs_property_list_item_count(prop);i++){
                if(Native.obs_property_list_item_disabled(prop,i)!=0)continue;
                var c=new Choice{Window=window,Id=Native.Text(Native.obs_property_list_item_string(prop,i)),Name=Native.Text(Native.obs_property_list_item_name(prop,i))};
                if(c.Id==""||c.Id=="INVALID")continue;
                if(window){
                    var parts=c.Id.Split(':');
                    if(parts.Length!=3)continue;
                    c.Title=Decode(parts[0]);
                    if(String.IsNullOrWhiteSpace(c.Title))continue;
                    c.Handle=Native.FindWindow(Decode(parts[1]),c.Title);
                    Native.GetWindowThreadProcessId(c.Handle,out c.Pid);
                    if(c.Pid==Process.GetCurrentProcess().Id||!c.Matches())continue;
                }
                result.Add(c);
            }
        }finally{Native.obs_properties_destroy(props);}
        return window?result.Where(c=>result.Count(x=>String.Equals(c.Title,x.Title,StringComparison.OrdinalIgnoreCase))==1).ToList():result;
    }
    static P Data(object obj){return Need(Native.obs_data_create_from_json(Native.Utf(new JavaScriptSerializer().Serialize(obj))),"配置读取失败");}
    static P MakeSource(string kind,string name,object obj){
        P data=Data(obj);
        try{return Need(Native.obs_source_create(kind,name,data,P.Zero),"无法创建采集源");}
        finally{Native.obs_data_release(data);}
    }
    static string DefaultId(bool input){
        IDevices devices=null;IEndpoint endpoint=null;
        try{
            devices=(IDevices)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
            devices.GetDefaultAudioEndpoint(input?1:0,input?2:0,out endpoint);
            string id;endpoint.GetId(out id);return id;
        }catch{return "";}
        finally{if(endpoint!=null)Marshal.ReleaseComObject(endpoint);if(devices!=null)Marshal.ReleaseComObject(devices);}
    }
    internal List<Choice> Devices(bool input){
        var list=new List<Choice>();
        var props=Need(Native.obs_get_source_properties(input?"wasapi_input_capture":"wasapi_output_capture"),"无法枚举声音设备");
        try{
            var prop=Need(Native.obs_properties_get(props,"device_id"),"找不到音频设备列表");
            for(long i=0;i<Native.obs_property_list_item_count(prop);i++){
                string id=Native.Text(Native.obs_property_list_item_string(prop,i));
                if(id==""||id=="default"||Native.obs_property_list_item_disabled(prop,i)!=0)continue;
                list.Add(new Choice{Id=id,Name=Native.Text(Native.obs_property_list_item_name(prop,i))});
            }
        }finally{Native.obs_properties_destroy(props);}
        var current=DefaultId(input);
        var found=list.FirstOrDefault(x=>String.Equals(x.Id,current,StringComparison.OrdinalIgnoreCase));
        if(list.Count>0)list.Insert(0,new Choice{Id="default",Name=(input?"默认通信输入":"跟随系统输出")+(found==null?"":" · "+found.Name)});
        return list;
    }
    internal void Select(Choice c,bool sound,int monitorMethod=2,string outputId=null,bool hdr=false){
        if(Active)throw new InvalidOperationException("请先停播");
        Clear();
        if(c==null)return;
        if(!c.Matches())throw new InvalidOperationException("窗口已变化，请刷新再选择");
        try{
            scene=Need(Native.obs_scene_create_private("Preview"),"无法创建场景");
            if(c.Window)source=MakeSource("window_capture","Selected Window",new {window=c.Id,priority=0,method=2,force_sdr=!hdr,client_area=true,capture_audio=false,cursor=true});
            else source=MakeSource("monitor_capture","Selected Display",new {monitor_id=c.Id,method=monitorMethod,capture_cursor=true,force_sdr=!hdr});
            item=Need(Native.obs_scene_add(scene,source),"无法加入场景");
            var bounds=new Native.Size{x=VideoW,y=VideoH};
            Native.obs_sceneitem_set_bounds_type(item,2);
            Native.obs_sceneitem_set_bounds(item,ref bounds);
            Native.obs_set_output_source(0,Native.obs_scene_get_source(scene));
            Current=c;
            SetPlayback(sound,outputId);
        }catch{Clear();throw;}
    }
    internal void SetPlayback(bool enabled,string outputId){
        if(!initialized)return;
        Native.obs_set_output_source(1,zero);
        if(audio!=zero){Native.obs_source_release(audio);audio=zero;}
        if(!enabled||Current==null)return;
        if(Current.Window&&outputId==null){
            var choice=List(true).FirstOrDefault(x=>x.Pid==Current.Pid&&x.Handle==Current.Handle);
            if(choice==null)throw new InvalidOperationException("找不到唯一的原窗口，未开启应用声音");
            audio=MakeSource("wasapi_process_output_capture","Application Audio",new {window=choice.Id,priority=0});
        }else{
            if(String.IsNullOrEmpty(outputId))throw new InvalidOperationException("请选择播放设备");
            audio=MakeSource("wasapi_output_capture","Device Audio",new {device_id=outputId});
        }
        Native.obs_set_output_source(1,audio);
    }
    P microphone,meter;
    Native.Meter onLevel;
    volatile float peakDb=-100;
    volatile int lastLevel;
    float micGain=1f;
    internal void SetMicPercent(double percent){
        if(double.IsNaN(percent))return;
        micGain=(float)(Math.Max(0,Math.Min(200,percent))/100);
        if(MicOn)Native.obs_source_set_volume(microphone,micGain);
    }
    internal bool MicOn {get{return microphone!=zero;}}
    internal float MicPeak {get{return unchecked((uint)(Environment.TickCount-lastLevel))<650?peakDb:float.NaN;}}
    internal void SetMic(bool enabled,string deviceId=null){
        if(enabled==MicOn)return;
        if(!enabled){
            Native.obs_set_output_source(2,zero);
            if(meter!=zero){
                if(onLevel!=null)Native.obs_volmeter_remove_callback(meter,onLevel,zero);
                Native.obs_volmeter_destroy(meter);meter=zero;onLevel=null;
            }
            Native.obs_source_release(microphone);microphone=zero;peakDb=-100;
            return;
        }
        if(!Ready||Current==null)throw new InvalidOperationException("请先预览，再开启麦克风");
        try{
            if(String.IsNullOrEmpty(deviceId))throw new InvalidOperationException("请先选择麦克风");
            microphone=MakeSource("wasapi_input_capture","Microphone",new {device_id=deviceId});
            Native.obs_source_set_volume(microphone,micGain);
            meter=Need(Native.obs_volmeter_create(0),"无法创建麦克风电平表");
            if(Native.obs_volmeter_attach_source(meter,microphone)==0)throw new InvalidOperationException("无法读取麦克风电平");
            var levels=new float[1];
            lastLevel=unchecked(Environment.TickCount-1000);
            onLevel=delegate(P p,P mag,P peak,P input){
                if(peak==zero)return;
                Marshal.Copy(peak,levels,0,1);
                peakDb=levels[0];lastLevel=Environment.TickCount;
            };
            Native.obs_volmeter_add_callback(meter,onLevel,zero);
            Native.obs_set_output_source(2,microphone);
        }catch{SetMic(false);throw;}
    }
    internal void Clear(){
        Current=null;
        if(!initialized)return;
        SetMic(false);
        Native.obs_set_output_source(0,zero);
        Native.obs_set_output_source(1,zero);
        if(scene!=zero){Native.obs_scene_release(scene);scene=zero;}
        if(source!=zero){Native.obs_source_release(source);source=zero;}
        if(audio!=zero){Native.obs_source_release(audio);audio=zero;}
    }
    sealed class SubStream {
        internal string Tier;
        internal Cast Cast;
        internal P Service,VideoEnc,AudioEnc,Output;
    }
    Cast cast;
    readonly List<SubStream> subs=new List<SubStream>();
    internal bool RelayReady {get{return cast!=null&&cast.Ready;}}
    internal bool RelayFailed {get{return cast!=null&&cast.Failed;}}
    void StartSub(string tier,int w,int h,int kbps,uint fpsDiv,string preset){
        var sub=new SubStream{Tier=tier};
        P svcData=zero,vidData=zero,audData=zero;
        try{
            sub.Cast=new Cast(tier);
            sub.Cast.Begin();
            svcData=Data(new {server=sub.Cast.Local,key="stream"});
            vidData=Data(new {rate_control="CBR",bitrate=kbps,keyint_sec=1,preset=preset,profile="high",bf=0});
            sub.Service=Need(Native.obs_service_create_private("rtmp_custom","SubSvc_"+tier,svcData),"副流服务不可用");
            sub.VideoEnc=Need(Native.obs_video_encoder_create("h264_texture_amf","SubVid_"+tier,vidData,zero),"副流编码器不可用");
            Native.obs_encoder_set_scaled_size(sub.VideoEnc,(uint)w,(uint)h);
            Native.obs_encoder_set_gpu_scale_type(sub.VideoEnc,4);
            if(fpsDiv>1)Native.obs_encoder_set_frame_rate_divisor(sub.VideoEnc,fpsDiv);
            Native.obs_encoder_set_video(sub.VideoEnc,Native.obs_get_video());
            sub.Output=Need(Native.obs_output_create("rtmp_output","SubLive_"+tier,zero,zero),"副流输出不可用");
            Native.obs_output_set_service(sub.Output,sub.Service);
            Native.obs_output_set_video_encoder(sub.Output,sub.VideoEnc);
            audData=Data(new {bitrate=tier=="low"?64:96});
            sub.AudioEnc=Need(Native.obs_audio_encoder_create("ffmpeg_aac","Audio_"+tier,audData,0,zero),"副流音频编码不可用");
            Native.obs_encoder_set_audio(sub.AudioEnc,Native.obs_get_audio());
            Native.obs_output_set_audio_encoder(sub.Output,sub.AudioEnc,0);
            Native.obs_output_set_reconnect_settings(sub.Output,0,2);
            if(Native.obs_output_start(sub.Output)==0)throw new InvalidOperationException();
            subs.Add(sub);
        }catch{
            ReleaseSub(sub);
        }finally{
            if(svcData!=zero)Native.obs_data_release(svcData);
            if(vidData!=zero)Native.obs_data_release(vidData);
            if(audData!=zero)Native.obs_data_release(audData);
        }
    }
    void ReleaseSub(SubStream sub){
        if(sub==null)return;
        if(sub.Output!=zero){Native.obs_output_force_stop(sub.Output);Native.obs_output_release(sub.Output);sub.Output=zero;}
        if(sub.Cast!=null){sub.Cast.Dispose();sub.Cast=null;}
        if(sub.AudioEnc!=zero){Native.obs_encoder_release(sub.AudioEnc);sub.AudioEnc=zero;}
        if(sub.VideoEnc!=zero){Native.obs_encoder_release(sub.VideoEnc);sub.VideoEnc=zero;}
        if(sub.Service!=zero){Native.obs_service_release(sub.Service);sub.Service=zero;}
    }
    internal void Start(){
        if(Active||!Ready||Current==null||!Current.Matches(true))throw new InvalidOperationException("请先确认预览");
        ReleaseStream();
        cast=new Cast("high");
        try{cast.Begin();}catch{cast.Dispose();cast=null;throw;}
        P serviceData=Data(new {server=cast.Local,key="stream"});
        P videoData=Data(new {rate_control="CBR",bitrate=VideoKbps,keyint_sec=1,preset="quality",profile="high",bf=0});
        P audioData=Data(new {bitrate=192});
        try{
            service=Need(Native.obs_service_create_private("rtmp_custom","Private",serviceData),"推流服务不可用");
            videoEnc=Need(Native.obs_video_encoder_create("h264_texture_amf","Video",videoData,zero),"未检测到 AMD H.264 硬件编码器");
            audioEnc=Need(Native.obs_audio_encoder_create("ffmpeg_aac","Audio",audioData,0,zero),"AAC 编码器不可用");
            Native.obs_encoder_set_video(videoEnc,Native.obs_get_video());
            Native.obs_encoder_set_audio(audioEnc,Native.obs_get_audio());
            output=Need(Native.obs_output_create("rtmp_output","Live",zero,zero),"RTMP 输出不可用");
            Native.obs_output_set_service(output,service);
            Native.obs_output_set_video_encoder(output,videoEnc);
            Native.obs_output_set_audio_encoder(output,audioEnc,0);
            Native.obs_output_set_reconnect_settings(output,0,2);
            if(Native.obs_output_start(output)==0)throw new InvalidOperationException("开播失败，请检查编码器及推流设置");
            // Best-effort companion streams so viewers can freely switch quality without affecting the host.
            StartSub("low",512,288,300,3,"balanced");
            StartSub("mid",1280,720,1300,2,"balanced");
        }catch{ReleaseStream();throw;}
        finally{Native.obs_data_release(serviceData);Native.obs_data_release(videoData);Native.obs_data_release(audioData);}
    }
    internal void Stop(){
        foreach(var sub in subs){if(sub.Output!=zero)Native.obs_output_force_stop(sub.Output);if(sub.Cast!=null){sub.Cast.Dispose();sub.Cast=null;}}
        if(output!=zero)Native.obs_output_force_stop(output);
        if(cast!=null){cast.Dispose();cast=null;}
    }
    internal void ReleaseStream(){
        foreach(var sub in subs)ReleaseSub(sub);
        subs.Clear();
        if(cast!=null){cast.Dispose();cast=null;}
        if(output!=zero){Native.obs_output_release(output);output=zero;}
        if(videoEnc!=zero){Native.obs_encoder_release(videoEnc);videoEnc=zero;}
        if(audioEnc!=zero){Native.obs_encoder_release(audioEnc);audioEnc=zero;}
        if(service!=zero){Native.obs_service_release(service);service=zero;}
    }
    public void Dispose(){
        if(!initialized)return;
        Stop();
        if(display!=zero){
            Native.obs_display_remove_draw_callback(display,draw,zero);
            Native.obs_display_destroy(display);display=zero;
        }
        Clear();ReleaseStream();Native.obs_shutdown();initialized=false;
    }
}
