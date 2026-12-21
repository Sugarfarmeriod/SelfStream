using System;
using System.Text;
using System.Runtime.InteropServices;
using P=System.IntPtr;

internal static class Native {
    [DllImport("kernel32")] internal static extern bool SetDefaultDllDirectories(uint flags);
    [DllImport("kernel32",CharSet=CharSet.Unicode)] internal static extern P AddDllDirectory(string path);
    [DllImport("user32",CharSet=CharSet.Unicode)] internal static extern P FindWindow(string cl,string title);
    [DllImport("user32")] internal static extern bool IsWindow(P hwnd);
    [DllImport("user32")] internal static extern bool IsWindowVisible(P hwnd);
    [DllImport("user32")] internal static extern bool IsIconic(P hwnd);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(P hwnd,out uint pid);
    [DllImport("user32")] internal static extern bool SetWindowDisplayAffinity(P hwnd,uint flag);
    [DllImport("user32",CharSet=CharSet.Unicode)] internal static extern int GetWindowText(P hwnd,StringBuilder title,int size);
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { internal int left,top,right,bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct Pt { internal int x,y; }
    [DllImport("user32")] internal static extern bool GetClientRect(P hwnd,out Rect rect);
    [DllImport("user32")] internal static extern bool ClientToScreen(P hwnd,ref Pt pt);
    [DllImport("user32")] internal static extern int GetWindowLong(P hwnd,int index);
    [DllImport("user32")] internal static extern int SetWindowLong(P hwnd,int index,int value);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] internal struct DisplayDevice {
        internal int cb;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] internal string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string DeviceString;
        internal int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string DeviceKey;
    }
    [DllImport("user32",CharSet=CharSet.Unicode)] internal static extern bool EnumDisplayDevices(string device,uint devNum,ref DisplayDevice displayDevice,uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void Meter(P param,P magnitude,P peak,P inputPeak);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl)] internal static extern P obs_volmeter_create(int type);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl)] internal static extern byte obs_volmeter_attach_source(P meter,P source);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl)] internal static extern void obs_volmeter_add_callback(P meter,Meter callback,P param);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl)] internal static extern void obs_volmeter_remove_callback(P meter,Meter callback,P param);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl)] internal static extern void obs_volmeter_destroy(P meter);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl)] internal static extern void obs_source_set_volume(P source,float volume);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl)] internal static extern float obs_source_get_volume(P source);
    internal delegate bool EnumProc(P hwnd,P param);
    [DllImport("user32")] internal static extern bool EnumWindows(EnumProc cb,P param);
    [StructLayout(LayoutKind.Sequential)] internal struct Video {
        internal P module;
        internal int fps,den,baseW,baseH,outW,outH,format,adapter,gpu,color,range,scale;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Audio { internal int hz, layout; }
    [StructLayout(LayoutKind.Sequential)] internal struct Display { internal P hwnd; internal int w,h,num,format,z,adapter; }
    [StructLayout(LayoutKind.Sequential)] internal struct Size { internal float x,y; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void Draw(P param,uint width,uint height);
    internal static byte[] Utf(string s){return Encoding.UTF8.GetBytes(s+"\0");}
    internal static string Text(P p){
        if(p==P.Zero)return "";
        int len=0;while(len<32768 && Marshal.ReadByte(p,len)!=0)len++;
        byte[] bytes=new byte[len];Marshal.Copy(p,bytes,0,len);
        return Encoding.UTF8.GetString(bytes);
    }
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern byte obs_startup(string lang,byte[] config,P store);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_shutdown();
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_get_version_string();
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern int obs_reset_video(ref Video v);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern byte obs_reset_audio(ref Audio a);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern int obs_open_module(out P module,string path,string data);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern byte obs_init_module(P module);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_post_load_modules();
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_get_latest_input_type_id(string id);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_get_source_properties(string id);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_properties_get(P props,string name);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern long obs_property_list_item_count(P prop);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern byte obs_property_list_item_disabled(P prop,long i);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_property_list_item_name(P prop,long i);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_property_list_item_string(P prop,long i);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_properties_destroy(P props);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_data_create_from_json(byte[] json);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_data_release(P data);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_source_create_private(string id,string name,P settings);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_source_create(string id,string name,P settings,P hotkeys);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_source_release(P source);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern uint obs_source_get_width(P source);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern uint obs_source_get_height(P source);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_scene_create_private(string name);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_scene_get_source(P scene);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_scene_add(P scene,P source);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_sceneitem_set_bounds_type(P item,int type);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_sceneitem_set_bounds(P item,ref Size size);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_scene_release(P scene);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_set_output_source(uint index,P source);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_display_create(ref Display data,uint color);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_display_resize(P display,uint w,uint h);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_display_set_enabled(P display,byte enabled);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_display_add_draw_callback(P display,Draw draw,P param);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_display_remove_draw_callback(P display,Draw draw,P param);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_display_destroy(P display);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_render_main_texture();
    [DllImport("obs.dll")] internal static extern void obs_set_video_levels(float white,float peak);
    [DllImport("obs.dll")] internal static extern void gs_ortho(float l,float r,float t,float b,float near,float far);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_get_video();
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_get_audio();
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_video_encoder_create(string id,string name,P settings,P hotkeys);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_audio_encoder_create(string id,string name,P settings,long mixer,P hotkeys);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_encoder_set_video(P encoder,P video);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_encoder_set_scaled_size(P encoder,uint width,uint height);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_encoder_set_gpu_scale_type(P encoder,int scaleType);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern byte obs_encoder_set_frame_rate_divisor(P encoder,uint divisor);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_encoder_set_audio(P encoder,P audio);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_encoder_release(P encoder);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_service_create_private(string id,string name,P data);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_service_release(P service);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern P obs_output_create(string id,string name,P settings,P hotkeys);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_output_set_video_encoder(P output,P encoder);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_output_set_audio_encoder(P output,P encoder,long idx);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_output_set_service(P output,P service);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_output_set_reconnect_settings(P output,int count,int sec);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern byte obs_output_start(P output);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_output_stop(P output);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_output_force_stop(P output);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern byte obs_output_active(P output);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern byte obs_output_reconnecting(P output);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern int obs_output_get_total_frames(P output);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern ulong obs_output_get_total_bytes(P output);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern int obs_output_get_frames_dropped(P output);
    [DllImport("obs.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)] internal static extern void obs_output_release(P output);
}
