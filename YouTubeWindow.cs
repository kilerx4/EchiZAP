using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace EchiZAP;
public partial class Shell {
    YouTubeRelay? youtube;
    string appliedVideo="false";
    void ResetVideo(){
        StopTraffic();youtube?.Disconnect(true);
        mediaChoice.Reset();endpoints=new();appliedVideo=videoScope="false";yandexOnly=appliedOnly=[];
        nextVideo=default;
        if(wire!=null)wire=wire with{Video=null};
        cards[1].Clear();
    }
    void LaunchYouTube(object sender,RoutedEventArgs e)=>OpenYouTube(null);
    void LaunchVideo(object sender,RoutedEventArgs e){
        if(!CanRelay)return;
        var box=new TextBox{Background=Brushes.Transparent,Foreground=Foreground,CaretBrush=Foreground,
            FontSize=15,Padding=new Thickness(10),MaxLength=4096,BorderBrush=Brushes.MediumPurple};
        var hint=new TextBlock{Margin=new Thickness(0,9,0,20),TextWrapping=TextWrapping.Wrap,Opacity=.85,
            Text=Ui.L("Ролик откроется в Яндекс Браузере без звука. Звук можно включить в плеере.",
                      "Playback starts muted in Yandex Browser. Use the player controls to unmute.")};
        var panel=new StackPanel{Margin=new Thickness(22)};
        var dialog=new Window{Owner=this,Title="EchiZAP · YouTube",Background=Background,Foreground=Foreground,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=490,SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Content=panel};
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var style=(Style)FindResource(typeof(Button));
        var cancel=new Button{Content=Ui.L("Отмена","Cancel"),IsCancel=true,Style=style};
        var play=new Button{Content=Ui.L("Открыть","Play"),IsDefault=true,Style=style,
            Margin=new Thickness(8,0,0,0),Background=new SolidColorBrush(Color.FromRgb(175,235,216)),Foreground=Brushes.Black};
        panel.Children.Add(new TextBlock{FontSize=18,Margin=new Thickness(0,0,0,12),
            Text=Ui.L("Ссылка на видео YouTube","YouTube video link")});
        panel.Children.Add(box);panel.Children.Add(hint);panel.Children.Add(buttons);
        buttons.Children.Add(cancel);buttons.Children.Add(play);
        string? id=null;
        play.Click+=(_,_)=>{
            id=YouTubePlayer.Id(box.Text);
            if(id!=null){dialog.DialogResult=true;return;}
            hint.Foreground=Brushes.LightSalmon;
            hint.Text=Ui.L("Вставьте ссылку на ролик с youtube.com или youtu.be.",
                           "Paste a video link from youtube.com or youtu.be.");
            box.Focus();box.SelectAll();
        };
        dialog.ContentRendered+=(_,_)=>box.Focus();
        if(dialog.ShowDialog()==true&&id!=null)OpenYouTube(id);
    }
    void OpenYouTube(string? video){
        if(!CanRelay){
            Event(Ui.L("YouTube · дождитесь запуска движка и повторите.","YouTube · wait for the engine to start and retry."),Card.Amber);
            return;
        }
        try{
            youtube??=new YouTubeRelay(AntigravityLaunch.BrowserOwner,(host,ip,node,profile,token)=>
                Dispatcher.InvokeAsync(()=>VideoSocket(ip,node,profile,token),DispatcherPriority.Normal,token).Task.Unwrap(),
                (node,token)=>Dispatcher.InvokeAsync(()=>YouTubeRelay.Preferred(mediaChoice,node,cards[1].Rule.Mode),
                    DispatcherPriority.Normal,token).Task);
            using var child=AntigravityLaunch.YouTube(youtube,video);
            Log.Add(ActionKind.VideoWindow,Area.YouTube,Outcome.Waiting);
            Event(Ui.L("YouTube · отдельное окно Яндекс Браузера","YouTube · separate Yandex Browser window"));
        }catch(Exception ex){
            Log.Add(ActionKind.VideoWindow,Area.YouTube,Outcome.Failed);
            Event(Ui.L("YouTube · ошибка запуска · ","YouTube · launch failed · ")+ex.GetType().Name,Card.Red);
        }
    }
    bool VideoEnabled=>ready&&!preview&&running&&!shutting&&!VpnHold&&wire!=null&&cards[1].Rule.Effective>=0;
    bool CanRelay=>VideoEnabled&&engine.Alive;
    async Task<Socket> VideoSocket(IPAddress ip,VideoNode? node,int planned,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        if(!VideoEnabled||!engine.Alive&&!busy)throw new IOException();
        var route=wire!;
        var resolver=endpoints;
        resolver.Pin(ip,node);
        bool Included()=>appliedVideo.Trim('(',')').Split(" or ").Contains("remoteAddr=="+ip);
        if(!Included()||node!=null&&route.Video!=node){
            nextVideo=default;
            Step();
        }
        // Never send a cold media handshake before the exact address is covered.
        while(!Included()||!engine.Alive){
            await Task.Delay(100,cancel);
            if(!VideoEnabled||resolver!=endpoints||!route.SameLink(wire))throw new IOException();
            if(!busy&&!pending){nextVideo=default;Step();}
        }
        if(!CanRelay||resolver!=endpoints||!route.SameLink(wire))throw new IOException();
        var rule=cards[1].Rule;
        // The relay chose this exact node's order before the first handshake.
        // Never learn a manual profile as an automatic choice during a mode change.
        if(node!=null&&(rule.Mode==0)!=(planned>=0))throw new IOException();
        int profile=node!=null&&rule.Mode==0?planned:rule.Effective;
        var test=route with{Candidate=profile,Ports=new()};
        var socket=await test.Dial(ip.ToString(),443,cancel).ConfigureAwait(false);
        if(node!=null)Log.Add(ActionKind.VideoWindow,Area.YouTube,Outcome.Tcp,profile+1);
        return socket;
    }
}
