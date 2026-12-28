#if CHECKUI
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Capture;
namespace BlipUI;
public partial class Main{
 GraphicsCaptureItem testSource;
 readonly System.Collections.Concurrent.ConcurrentBag<int> seen=new();
 [DllImport("user32.dll")]static extern bool PostMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
 static System.Collections.Generic.List<Source> SampleWindows()=>new(){
  new(0,1,"Visual Studio Code","src / capture.cs - Blip"),
  new(0,2,"Discord","general · Studio"),
  new(0,3,"Firefox","Stream preview"),
  new(0,4,"Windows Terminal","PowerShell"),
  new(0,5,"Notepad","Release notes.txt"),
  new(0,6,"File Explorer","Recordings"),
  new(0,0,"Display 1","Main display",null,"Test",2560,1440,true)
 };
 [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr hwnd,IntPtr z,int x,int y,int w,int h,uint flags);
 // The window must have no expand/maximize control and must stay Normal under page and OS requests.
 async Task CheckNoMaximize(bool controls){
  var c=web.CoreWebView2;
  if(await c.ExecuteScriptAsync("document.querySelector('#expand')!==null || document.querySelectorAll('.wide,[id*=expand]').length>0 || typeof expand!=='undefined'")!="false")throw new Exception("Expand or maximize control is still present");
  await c.ExecuteScriptAsync("for(const el of [$('canvas'),$('player'),$('screen'),document.body])if(el)el.dispatchEvent(new MouseEvent('dblclick',{bubbles:true}));1");
  var h=new WindowInteropHelper(this).Handle;
  PostMessage(h,0x0203,(IntPtr)1,(IntPtr)((120<<16)|300));
  PostMessage(h,0x00A3,(IntPtr)2,IntPtr.Zero);
  PostMessage(h,0x00A3,(IntPtr)1,IntPtr.Zero);
  PostMessage(h,0x0112,(IntPtr)0xF030,IntPtr.Zero);
  await Task.Delay(320);
  if(WindowState!=WindowState.Normal)throw new Exception("Window state changed to "+WindowState);
  if(await c.ExecuteScriptAsync("document.body.classList.contains('wide')")!="false")throw new Exception("Wide layout class appeared");
  var style=GetWindowLongPtr(h,-16).ToInt64();
  if((style&0x00010000L)!=0)throw new Exception("Window style still allows maximizing");
  if(!File.Exists("onscreen.flag")){
   WindowState=WindowState.Maximized;
   await Task.Delay(260);
   if(WindowState!=WindowState.Normal)throw new Exception("Maximize request was not refused");
  }
  if(controls){
   if(await c.ExecuteScriptAsync("(()=>{const r=$('go').getBoundingClientRect(),w=$('options').getBoundingClientRect();return r.width>0&&r.height>0&&r.left>=0&&r.right<=innerWidth+1&&r.bottom<=innerHeight+1&&w.width>0})()")!="true")throw new Exception("Primary controls are not visible inside the window");
   if(await c.ExecuteScriptAsync("getComputedStyle($('stage')).position")=="fixed")throw new Exception("Stage is still fullscreen-styled");
  }
  File.AppendAllText("verified.log"," maximize-off");
 }
 async Task VerifyLive(){
  await Task.Run(()=>Detector.Value.ResetStaticCache());
  var grid=new Grid();
  bool measure=File.Exists("speed.flag");
  bool hold=File.Exists("hold.flag");
  int width=measure?int.Parse(File.ReadAllText("speed.flag")):1280;
  int height=width*9/16;
  grid.Children.Add(new Image{Source=new BitmapImage(new Uri(Path.GetFullPath("fixture.png"))),Stretch=Stretch.Fill});
  var tick=new TextBlock{FontSize=30,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,Foreground=Brushes.Black,Text="v1"};
  var band=new System.Windows.Shapes.Rectangle{Width=80,Height=60,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(40,20,0,0),Fill=Brushes.Orange};
  grid.Children.Add(band);
  grid.Children.Add(tick);
  var fixture=new Window{WindowStyle=WindowStyle.None,Left=-16000,Top=-16000,Width=1280,Height=720,ShowInTaskbar=false,ShowActivated=false,Content=grid,Background=Brushes.White};
  fixture.Show();
  var handle=new WindowInteropHelper(fixture).Handle;
  var target=HwndSource.FromHwnd(handle).CompositionTarget;
  target.RenderMode=RenderMode.SoftwareOnly;
  SetWindowPos(handle,(IntPtr)1,10,10,width,height,16);
  fixture.UpdateLayout();await Task.Delay(600);
  testSource=CaptureItem(handle,false);
  var c=web.CoreWebView2;
  if(File.Exists("safe.flag")){await c.ExecuteScriptAsync("$('speed').lastElementChild.click()");await Task.Delay(180);}
  var job=StartLive(null);
  await Task.Delay(700);
  await CheckNoMaximize(false);
  if(measure){
   var clock=System.Diagnostics.Stopwatch.StartNew();int updates=0;
   bool warm=false;double start=0;int baseline=0,baselineSeen=0;
   while(clock.ElapsedMilliseconds<15000&&!job.IsCompleted){
    tick.Text=(++updates).ToString();
    await Task.Delay(9);
    if(!warm&&seen.Count>=3){
     warm=true;start=clock.Elapsed.TotalSeconds;
     baseline=liveFrames;baselineSeen=seen.Count;dmlMs=ocrMs=0;
    }
    if(warm&&clock.Elapsed.TotalSeconds-start>3.2)break;
   }
   var sec=clock.Elapsed.TotalSeconds-start;
   File.AppendAllText("fps.log",$"{DateTime.Now:T} {Detector.Value.Name} {testSource.Size.Width}x{testSource.Size.Height} {sec:F2}s analyzed={seen.Count-baselineSeen} shown={liveFrames-baseline} dml={dmlMs:F0}ms ocr={ocrMs:F0}ms native={liveW}x{liveH} html={await c.ExecuteScriptAsync("JSON.stringify([loaded,$('notice').textContent])")}\n");
  }else if(hold){
   File.AppendAllText("hold.log",$"live started {DateTime.Now:HH:mm:ss.fff}\n");
   var clock=System.Diagnostics.Stopwatch.StartNew();
   for(int step=1;step<=4;step++){
    await Task.Delay(2300);
    band.Width=80+step*70;tick.Text="step"+step;
    File.AppendAllText("hold.log",$"fixture step {step} at {clock.ElapsedMilliseconds}ms {DateTime.Now:HH:mm:ss.fff}\n");
   }
   await Task.Delay(3200);
   File.AppendAllText("hold.log",$"liveFrames={liveFrames} native={liveW}x{liveH} seen={seen.Count} elapsed={clock.ElapsedMilliseconds}ms html={await c.ExecuteScriptAsync("JSON.stringify([busy,loaded])")}\n");
  }else
  for(int frame=0;frame<130&&!job.IsCompleted;frame++){
   tick.Text=frame.ToString();
   await Task.Delay(70);
   if(seen.Count>8)break;
  }
  operation?.Cancel();await job;fixture.Close();
  File.AppendAllText("verified.log"," Live detections per frame: "+string.Join(",",seen));
  if(seen.Count<2||!Enumerable.Any(seen,t=>t>0))throw new Exception("Test window capture failed");
 }
}
#endif
