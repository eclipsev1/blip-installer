using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace BlipSetup;
static class Preview {
    [STAThread] static void Main(string[] args){
        bool fail=Array.IndexOf(args,"--fail")>=0;
        async Task Demo(IProgress<Step> progress,CancellationToken token){
            for(int i=0;i<=100;i++){
                if(i==43&&fail){fail=false;throw new IOException("Connection lost. Check your internet and try again.");}
                progress.Report(new Step(i<8?"Checking made23/Blip":i<77?"Downloading models":i<92?"Verifying files":"Finishing setup",i));
                await Task.Delay(40,token);
            }
            await Task.Delay(220,token);
        }
        var app=new Application();
        var w=new SetupWindow(Demo,true);
        if(Array.IndexOf(args,"--review")>=0){
            w.Left=-18000;w.Top=-18000;w.WindowStartupLocation=WindowStartupLocation.Manual;w.ShowInTaskbar=false;
            w.Loaded+=async (_,_)=>{
                void Shot(string name){
                    var bmp=new RenderTargetBitmap(656,436,96,96,PixelFormats.Pbgra32);
                    bmp.Render(w);
                    var encoder=new JpegBitmapEncoder{QualityLevel=93};
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var f=File.Create(name+".jpg");encoder.Save(f);
                }
                await Task.Delay(600);Shot("welcome");w.Next(null,null);
                await Task.Delay(1600);Shot("progress");await Task.Delay(1700);
                if (w.ActionText.Text=="Try again"){
                    Shot("retry");
                    w.Next(null,null);
                }
                for(int i=0;i<100&&w.ActionText.Text!="Done";i++)await Task.Delay(100);
                if(w.ActionText.Text!="Done")Environment.ExitCode=1;
                await Task.Delay(350);Shot("finish");w.Close();
            };
        }
        app.Run(w);
    }
}
