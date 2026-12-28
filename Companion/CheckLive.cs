#if CHECKUI
using System;
using System.IO;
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
 async Task VerifyLive(){
  await Task.Run(()=>Detector.Value.ResetStaticCache());
  var grid=new Grid();
  bool measure=File.Exists("speed.flag");
  int width=measure?int.Parse(File.ReadAllText("speed.flag")):1280;
  int height=width*9/16;
  grid.Children.Add(new Image{Source=new BitmapImage(new Uri(Path.GetFullPath("fixture.png")))});
  var tick=new TextBlock{FontSize=30,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,Foreground=Brushes.Black};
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
  await c.ExecuteScriptAsync("window.painted=0;window.paintError='';window.addEventListener('error',e=>paintError=e.message);const origPut=ctx.putImageData.bind(ctx);ctx.putImageData=(...args)=>{origPut(...args);painted++}");
  if(File.Exists("safe.flag")){await c.ExecuteScriptAsync("$('speed').lastElementChild.click()");await Task.Delay(180);}
  var job=StartLive(null);
  if(measure){
   var clock=System.Diagnostics.Stopwatch.StartNew();int updates=0;
   bool warm=false;double start=0;int baseline=0;
   while(clock.ElapsedMilliseconds<15000&&!job.IsCompleted){
    tick.Text=(++updates).ToString();
    await Task.Delay(9);
    if(!warm&&seen.Count>=3){
     await c.ExecuteScriptAsync("painted=0");
     warm=true;start=clock.Elapsed.TotalSeconds;
     baseline=seen.Count;dmlMs=ocrMs=0;
    }
    if(warm&&clock.Elapsed.TotalSeconds-start>3.2)break;
   }
   var sec=clock.Elapsed.TotalSeconds-start;
   var state=await c.ExecuteScriptAsync("JSON.stringify([painted,paintError,loaded,canvas.width,canvas.height,$('notice').textContent])");
   File.AppendAllText("fps.log",$"{DateTime.Now:T} {Detector.Value.Name} {testSource.Size.Width}x{testSource.Size.Height} {sec:F2}s analyzed={seen.Count-baseline} dml={dmlMs:F0}ms ocr={ocrMs:F0}ms canvas={state}\n");
  }else
  for(int frame=0;frame<130&&!job.IsCompleted;frame++){
   tick.Text=frame.ToString();
   await Task.Delay(70);
   if(seen.Count>8)break;
  }
  operation?.Cancel();await job;fixture.Close();
  File.AppendAllText("verified.log"," Live detections per frame: "+string.Join(",",seen));
  if(seen.Count<2||!System.Linq.Enumerable.Any(seen,t=>t>0))throw new Exception("Test window capture failed");
 }
}
#endif
