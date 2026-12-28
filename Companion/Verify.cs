#if CHECKUI
using System;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
namespace BlipUI;
public partial class Main {
 Func<bool,string> testPick;
 [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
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
 async Task Verify(string[] args){
  var c=web.CoreWebView2;
  async Task Shot(string name){await Task.Delay(550);using var file=File.Create(name+".jpg");await c.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg,file);}
  // Live screen protection, screen capture and the desktop overlay were removed in 0.2.9.
  if(await c.ExecuteScriptAsync("document.querySelector('#modes')!==null || document.querySelector('#chooser')!==null || document.querySelector('#pending')!==null || document.body.textContent.includes('Start live protection') || document.body.textContent.includes('Cover display')")!="false")throw new Exception("Live/overlay controls are still present");
  if(File.Exists("headless.flag")){
   var path=Path.GetFullPath("Headless test.mp4");
   var expected=Path.ChangeExtension(path,null)+"-blip.mp4";
   if(File.Exists(expected))File.Delete(expected);
   await Open(path);
   if(input==null||first==null)throw new Exception("Headless test video did not open");
   System.Windows.Clipboard.SetText("blip-clipboard-sentinel");
   await c.ExecuteScriptAsync("$('copy').click()");
   for(int i=0;i<900&&!File.Exists(expected);i++)await Task.Delay(100);
   await Task.Delay(500);
   if(!File.Exists(expected)||new FileInfo(expected).Length==0)throw new Exception("Run headless did not export "+expected);
   if(System.Windows.Clipboard.GetText()!="blip-clipboard-sentinel")throw new Exception("Run headless changed the clipboard");
   if(await c.ExecuteScriptAsync("$('copy').textContent.includes('Run headless')")!="true")throw new Exception("Run headless button did not reset");
   File.AppendAllText("verified.log"," headless-ok");
   return;
  }
  if(File.Exists("large.flag")){
   input=Path.GetFullPath("Long sample.mp4");Post("title",Path.GetFileName(input));LoadVideo(false);
   var report="large.log";
   File.WriteAllText(report,"Testing local video\n");
   await Task.Delay(1350);
   async Task State(){File.AppendAllText(report,await c.ExecuteScriptAsync("JSON.stringify([video.error?.message,video.readyState,video.duration,video.currentTime,video.paused,video.hidden,loaded])")+"\n");}
   await State();
   await c.ExecuteScriptAsync("video.muted=true;$('play').click()");await Task.Delay(660);await State();
   await c.ExecuteScriptAsync("video.currentTime=6.5");await Task.Delay(500);await State();
   await c.ExecuteScriptAsync("video.pause();video.currentTime=1.1");await Task.Delay(500);await State();
   return;
  }
  if(File.Exists("flow.flag")){
   await Shot("dark");
   await c.ExecuteScriptAsync("$('styles').lastElementChild.click()");
   if (await c.ExecuteScriptAsync("$('go').textContent.includes('Masked')")!="true")throw new Exception("Solid label");
   await c.ExecuteScriptAsync("$('styles').firstElementChild.click()");
   await c.ExecuteScriptAsync("controls[4].click()");
   await Task.Delay(150);
   if(await c.ExecuteScriptAsync("controls[4].getAttribute('aria-checked')!=='false'||!flags.every((v,i)=>i===4?!v:v)")!="false"||on[4])throw new Exception("Category toggle did not update");
   await c.ExecuteScriptAsync("controls[4].click()");
   await Task.Delay(150);
   if(!on[4])throw new Exception("Category toggle did not restore");
   if(live||delay!=500)throw new Exception("Export defaults");
   string report="flow.log";File.WriteAllText(report,"Start\n");
   var path=Path.GetFullPath("Export test 24.mp4");
   var dest=Path.GetFullPath("New export "+Guid.NewGuid().ToString("N")[..6]+".mp4");
   var start=DateTime.UtcNow;
   testPick=save=>{File.AppendAllText(report,save?"Save\n":"Open\n");return save?dest:path;};
   await c.ExecuteScriptAsync("window.events=[];bridge.addEventListener('message',e=>events.push(e.data.type+':'+(['picture','scanFrame'].includes(e.data.type)?'':e.data.value)));$('go').click()");
   for(int i=0;i<1500;i++){
    await Task.Delay(130);
    if(i==3||i==12)File.AppendAllText(report,"\n"+(DateTime.UtcNow-start).TotalMilliseconds+" "+await c.ExecuteScriptAsync("JSON.stringify([video.readyState,video.error?.message,video.hidden,loaded,busy,finished])")+"\n");
    if(!Locked&&!picking&&i>4)break;
   }
   await Task.Delay(400);
   File.AppendAllText(report,await c.ExecuteScriptAsync("JSON.stringify([events, $('result').hidden,$('result').textContent])"));
   await Task.Delay(950);await Shot("finished-player");
   await c.ExecuteScriptAsync("video.muted=true;$('play').click()");
   await Task.Delay(650);
   File.AppendAllText(report,"\nPLAY "+await c.ExecuteScriptAsync("JSON.stringify([video.readyState,video.error?.message,video.currentTime,video.hidden,loaded,busy,finished])")+"\n");
   await c.ExecuteScriptAsync("video.pause();video.currentTime=2.5");
   await Task.Delay(300);
   File.AppendAllText(report,"\nSEEK "+await c.ExecuteScriptAsync("JSON.stringify([video.readyState,video.currentTime])")+"\n");
   if(await c.ExecuteScriptAsync("video.readyState>=2&&video.currentTime>2&&finished")!="true")throw new Exception("Saved MP4 seek failed");
   if(!File.Exists(dest))throw new Exception("Missing one-click export");
   File.AppendAllText(report,"\nPicker, explicit selection, export and playback passed.");
   return;
  }
  if(File.Exists("live-only.flag"))throw new Exception("Live mode was removed in 0.2.9");
  await Shot("main");
  await CheckNoMaximize(true);
  if(live)throw new Exception("Live enabled on launch");
  if(on.Length!=6||!on.All(v=>v)||style!=0||delay!=500)throw new Exception("Default export state wrong");
  await c.ExecuteScriptAsync("document.querySelector('#styles button:nth-child(2)').click()");
  await Task.Delay(220);
  if(style!=1)throw new Exception("UI bridge not connected. State "+style);
  await Shot("export");
  await c.ExecuteScriptAsync("controls[3].click();document.querySelector('#styles button').click()");
  await Task.Delay(220);
  if(!on[3]||style!=0)throw new Exception("Export controls");
  if(args.Length==1&&File.Exists("test-in.mp4")){
   args=new[]{"verify-ui","test-in.mp4",Path.GetFullPath("wrapped-test.mp4")};
   await Open(Path.GetFullPath(args[1]));if(first==null)throw new Exception("No preview");
   await Shot("loaded");
   foreach(int method in new[]{2,1,0}){
    await c.ExecuteScriptAsync("document.querySelectorAll('#styles button')["+method+"].click()");
    await Task.Delay(300);
    if(style!=method)throw new Exception("Mask state");
   }
   await Write(Path.GetFullPath(args[2]));
   if(!File.Exists(args[2]))throw new Exception("No export");
   File.WriteAllText("verified.log",Detector.Value.Name+" "+first.Masks.Count);
  }
  File.AppendAllText("verified.log"," UI OK");
 }
}
#endif
