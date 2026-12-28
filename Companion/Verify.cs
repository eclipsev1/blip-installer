#if CHECKUI
using System;
using System.Threading.Tasks;
using System.IO;
using Microsoft.Web.WebView2.Core;
namespace BlipUI;
public partial class Main {
 Func<bool,string> testPick;
 async Task Verify(string[] args){
  var c=web.CoreWebView2;
  async Task Shot(string name){await Task.Delay(550);using var file=File.Create(name+".jpg");await c.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg,file);}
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
  if(File.Exists("speed.flag")){
   await c.ExecuteScriptAsync("document.querySelector('#modes button:last-child').click()");
   await Task.Delay(250);await VerifyLive();return;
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
   await c.ExecuteScriptAsync("document.querySelector('#modes button:last-child').click();document.querySelector('#speed button:last-child').click();controls[4].click()");
   await Task.Delay(280);
   if(await c.ExecuteScriptAsync("$('go').disabled && !$('chooser').hidden && $('sources').childElementCount===6")!="true")throw new Exception("Missing sources or Start enabled");
   await c.ExecuteScriptAsync("$('sources').firstElementChild.click()");
   if(await c.ExecuteScriptAsync("$('go').disabled")!="false"||Locked)throw new Exception("Window selection did not arm");
   await Shot("dark-live");
   await c.ExecuteScriptAsync("$('search').value='terminal';$('search').oninput()");
   if(await c.ExecuteScriptAsync("$('go').disabled && $('sources').childElementCount===1 && $('sources').textContent.includes('Terminal')")!="true")throw new Exception("Search retained a hidden source");
   await c.ExecuteScriptAsync("$('search').value='';$('search').oninput()");
   await c.ExecuteScriptAsync("$('tabs').lastElementChild.click()");
   if(await c.ExecuteScriptAsync("$('go').disabled")!="true")throw new Exception("Selection retained across tabs");
   await c.ExecuteScriptAsync("$('sources').firstElementChild.click()");
   await Shot("displays");
   await c.ExecuteScriptAsync("$('refresh').click()");
   await Task.Delay(200);
   if(await c.ExecuteScriptAsync("$('go').disabled")!="true"||Locked)throw new Exception("Refresh did not reset");
   if(!live||delay!=300||on[4])throw new Exception("Live controls");
   await c.ExecuteScriptAsync("document.querySelector('#modes button').click();controls[4].click()");
   await Task.Delay(220);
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
   await c.ExecuteScriptAsync("$('dismiss').click();$('go').click()");
   await Task.Delay(800);await c.ExecuteScriptAsync("if(busy)$('go').click()");
   for(int i=0;i<200&&Locked;i++)await Task.Delay(100);
   await Task.Delay(200);
   File.AppendAllText(report,"\n"+await c.ExecuteScriptAsync("JSON.stringify([busy,events.slice(-4)])"));
   File.AppendAllText(report,"\n"+(DateTime.UtcNow-start).TotalSeconds+" s");
   await c.ExecuteScriptAsync("document.querySelector('#modes button:last-child').click()");
   await Task.Delay(300);
   await VerifyLive();await Task.Delay(300);
   if(await c.ExecuteScriptAsync("!busy && !$('pending').hidden && $('chooser').hidden && $('sources').childElementCount===0")!="true")throw new Exception("Unsafe stop");
   File.AppendAllText(report,"\nPicker, explicit selection, timing, fixture capture and safe stop passed.");
   return;
  }
  if(File.Exists("live-only.flag")){
   await c.ExecuteScriptAsync("document.querySelector('#modes button:last-child').click();document.querySelector('#speed button:last-child').click()");
   await Task.Delay(450);
   await VerifyLive();return;
  }
  await Shot("main");
  await CheckNoMaximize(true);
  await c.ExecuteScriptAsync("document.querySelector('#modes button:last-child').click();controls[3].click();document.querySelector('#styles button:nth-child(2)').click()");
  await Shot("live");
  if(!live||delay!=0||on[3]||style!=1)throw new Exception("UI bridge not connected. State "+live+" "+delay+" "+style);
  await c.ExecuteScriptAsync("document.querySelector('#speed button:last-child').click()");
  await Task.Delay(230);
  if(delay!=300)throw new Exception("Extra Safe live delay failed");
  await Shot("extrasafe");
  await c.ExecuteScriptAsync("document.querySelector('#speed button').click()");
  await c.ExecuteScriptAsync("document.querySelector('#modes button').click();controls[3].click();document.querySelector('#styles button').click()");
  await Task.Delay(300);
  if(live||delay!=500||!on[3]||style!=0)throw new Exception("Export defaults");
  if(args.Length==1&&File.Exists("test-in.mp4")){
   args=new[]{"verify-ui","test-in.mp4",Path.GetFullPath("wrapped-test.mp4")};
   await Open(Path.GetFullPath(args[1]));if(first==null)throw new Exception("No preview");
   await Shot("loaded");
   foreach(int method in new[]{2,1,0}){
    await c.ExecuteScriptAsync("document.querySelectorAll('#styles button')["+method+"].click()");
    await Task.Delay(300);
    if(style!=method)throw new Exception("Mask state");
    if(method!=0)await Shot(method==2?"solid":"pixelate");
   }
   await Write(Path.GetFullPath(args[2]));
   if(!File.Exists(args[2]))throw new Exception("No export");
   File.WriteAllText("verified.log",Detector.Value.Name+" "+first.Masks.Count);
  }
  File.AppendAllText("verified.log"," UI OK");
  await c.ExecuteScriptAsync("document.querySelector('#modes button:last-child').click()");
  await Task.Delay(180);
  await VerifyLive();
 }
}

#endif
