using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Threading.Tasks;
using static EchiZAP.Ui;
namespace EchiZAP;

public partial class Shell{
    Brush originalPortrait=null!;
    AvatarPhoto? avatar;

    static ImageBrush PhotoBrush(AvatarPhoto photo){
        using var buffer=new MemoryStream(photo.Png,false);
        var bmp=new BitmapImage();
        bmp.BeginInit();bmp.CacheOption=BitmapCacheOption.OnLoad;bmp.StreamSource=buffer;bmp.EndInit();
        bmp.Freeze();
        return new ImageBrush(bmp){Stretch=Stretch.Fill,ViewboxUnits=BrushMappingMode.RelativeToBoundingBox};
    }
    void InitAvatar(){
        originalPortrait=PortraitFace.Fill;
        if(!preview&&AvatarPhoto.Saved(folder) is {} saved){
            PortraitFace.Fill=PhotoBrush(saved);
            avatar=saved;
        }
    }
    void EditAvatar(object sender,RoutedEventArgs e)=>AvatarDialog().ShowDialog();
    Window AvatarDialog(){
        var dialog=new Window{Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=420,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
            Title=L("Фото профиля","Profile photo"),Background=Card.B("#17151E"),Foreground=Foreground,
            FontFamily=FontFamily,FontSize=14,Icon=Icon,ShowInTaskbar=false};
        dialog.Resources[typeof(Button)]=Resources[typeof(Button)];
        var body=new StackPanel{Margin=new Thickness(24,18,24,22)};
        dialog.Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            MaxHeight=Math.Max(260,SystemParameters.WorkArea.Height-72)};
        var title=new TextBlock{Text=dialog.Title,FontSize=22,FontWeight=FontWeights.SemiBold};
        body.Children.Add(title);
        var help=new TextBlock{Text=L("Выберите фото и перетащите его внутри круга.","Choose a photo and drag it inside the circle."),
            TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,18),Foreground=Card.B("#C8BED9")};
        body.Children.Add(help);
        var ring=new Grid{Width=226,Height=226};
        ring.Children.Add(new Ellipse{Fill=(Brush)Resources["Aurora"]});
        ring.Children.Add(new Ellipse{Margin=new(3),Fill=Card.B("#17151E")});
        var face=new Ellipse{Margin=new(8)};
        RenderOptions.SetBitmapScalingMode(face,BitmapScalingMode.HighQuality);
        ring.Children.Add(face);body.Children.Add(ring);
        var zoomRow=new DockPanel{Margin=new(36,15,36,17)};
        var zoom=new Slider{Minimum=1,Maximum=4,SmallChange=.1,LargeChange=.25,Value=1,VerticalAlignment=VerticalAlignment.Center};
        System.Windows.Automation.AutomationProperties.SetName(zoom,L("Масштаб","Zoom"));
        zoomRow.Children.Add(new TextBlock{Text="−",FontSize=22,Margin=new(0,0,10,0)});
        var plus=new TextBlock{Text="+",FontSize=20,Margin=new(10,0,0,0)};
        DockPanel.SetDock(plus,Dock.Right);zoomRow.Children.Add(plus);zoomRow.Children.Add(zoom);body.Children.Add(zoomRow);
        var actions=new DockPanel();
        var pick=new Button{Content=L("Выбрать фото…","Choose photo…"),HorizontalAlignment=HorizontalAlignment.Left};
        var reset=new Button{Content=L("Вернуть Ехидну","Restore Echidna"),HorizontalAlignment=HorizontalAlignment.Right};
        actions.Children.Add(pick);actions.Children.Add(reset);body.Children.Add(actions);
        string info=L("JPG или PNG до 25 МБ. Фото останется на этом компьютере.","JPG or PNG up to 25 MB. Your photo stays on this computer.");
        var status=new TextBlock{Margin=new(0,12,0,16),TextWrapping=TextWrapping.Wrap,FontSize=13,MinHeight=36};
        body.Children.Add(status);
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=new Button{Content=L("Отмена","Cancel"),IsCancel=true,Margin=new(0,0,10,0)};
        var save=new Button{Content=L("Сохранить","Save"),IsDefault=true,Background=Card.B("#B1EBD3"),Foreground=Card.B("#172922")};
        footer.Children.Add(cancel);footer.Children.Add(save);body.Children.Add(footer);

        AvatarPhoto? photo=null;
        AvatarFrame? frame=null;
        ImageBrush? brush=null;
        Point? anchor=null;
        void Note(string? error=null){
            status.Text=error??info;status.Foreground=Card.B(error==null?"#BEB5CC":"#FFAEBA");
        }
        void Paint(double dx=0,double dy=0){
            if(frame==null||photo==null||brush==null)return;
            frame.Update(zoom.Value,dx,dy);
            brush.Viewbox=new Rect((double)frame.X/photo.Width,(double)frame.Y/photo.Height,
                (double)frame.Side/photo.Width,(double)frame.Side/photo.Height);
        }
        void Select(AvatarPhoto? next){
            var nextBrush=next==null?null:PhotoBrush(next);
            photo=next;frame=next==null?null:new AvatarFrame(next);brush=nextBrush;
            zoom.Value=1;zoom.IsEnabled=reset.IsEnabled=next!=null;
            face.Cursor=next==null?Cursors.Arrow:Cursors.SizeAll;
            face.Fill=brush??originalPortrait;
            Paint();Note();
        }
        zoom.ValueChanged+=(_,_)=>Paint();
        face.MouseLeftButtonDown+=(_,e)=>{if(frame!=null&&face.CaptureMouse())anchor=e.GetPosition(face);};
        face.MouseMove+=(_,e)=>{
            if(anchor is not {} start)return;
            var now=e.GetPosition(face);anchor=now;
            Paint((now.X-start.X)/face.ActualWidth,(now.Y-start.Y)/face.ActualHeight);
        };
        face.MouseLeftButtonUp+=(_,_)=>face.ReleaseMouseCapture();
        face.LostMouseCapture+=(_,_)=>anchor=null;
        face.MouseWheel+=(_,e)=>{if(frame!=null)zoom.Value=Math.Clamp(zoom.Value+.15*Math.Sign(e.Delta),1,4);};
        pick.Click+=async (_,_)=>{
            var chooser=new Microsoft.Win32.OpenFileDialog{Title=L("Выбрать фото","Choose photo"),
                Filter="JPEG, PNG|*.jpg;*.jpeg;*.png",CheckFileExists=true,AddToRecent=false};
            try{
                if(chooser.ShowDialog(dialog)!=true)return;
                body.IsEnabled=false;
                string path=chooser.FileName;
                var loaded=await Task.Run(()=>{using var f=File.OpenRead(path);return AvatarPhoto.Read(f);});
                if(dialog.IsVisible)Select(loaded);
            }catch{Note(L("Не удалось открыть фото. Выберите JPG или PNG до 25 МБ и 40 Мп.","Cannot open photo. Choose a JPG or PNG up to 25 MB and 40 MP."));}
            finally{body.IsEnabled=true;}
        };
        reset.Click+=(_,_)=>Select(null);
        save.Click+=(_,_)=>{
            try{
                var result=photo?.Crop(frame!);
                var fill=result==null?originalPortrait:PhotoBrush(result);
                if(!preview)AvatarPhoto.Save(folder,result);
                avatar=result;PortraitFace.Fill=fill;dialog.Close();
            }catch{Note(L("Не удалось сохранить фото. Проверьте доступ к папке приложения.","Cannot save photo. Check access to the application folder."));}
        };
        Select(avatar);
        return dialog;
    }
}
