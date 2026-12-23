using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using static EchiZAP.Ui;
namespace EchiZAP;

internal sealed partial class Dashboard {
    Border avatarFace=null!;
    AvatarPhoto? avatar;
    Bitmap? custom;
    static Bitmap Decode(AvatarPhoto photo){
        using var buffer=new MemoryStream(photo.Png,false);
        return new Bitmap(buffer);
    }
    ImageBrush Original()=>new(portrait){Stretch=Stretch.Fill,
        SourceRect=new RelativeRect(.218,.223,.529,.35254,RelativeUnit.Relative)};
    ImageBrush CurrentPhoto()=>custom==null?Original():new ImageBrush(custom){Stretch=Stretch.Fill};

    async Task EditPhoto(){
        Bitmap? selected=null;
        try{await PhotoDialog(item=>{selected?.Dispose();selected=item;}).ShowDialog(this);}
        finally{selected?.Dispose();}
    }
    Window PhotoDialog(Action<Bitmap?> track){
        string title=L("Фото профиля","Profile photo");
        var dialog=new Window{Title=title,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=420,SizeToContent=SizeToContent.Height,CanResize=false,ShowInTaskbar=false,Background=B("#17151E")};
        var body=new StackPanel{Margin=new Thickness(24,18,24,22),Spacing=14};
        dialog.Content=new ScrollViewer{Content=body,MaxHeight=Screens.ScreenFromWindow(this) is {} screen?
            Math.Max(280,screen.WorkingArea.Height/screen.Scaling-90):600};
        var heading=Text(title,22,"#FAF7FC");heading.FontWeight=FontWeight.SemiBold;
        body.Children.Add(heading);
        body.Children.Add(Text(L("Выберите фото и перетащите его внутри круга.","Choose a photo and drag it inside the circle.")));
        var face=new Border{CornerRadius=new CornerRadius(105)};
        var ring=new Border{Width=226,Height=226,CornerRadius=new CornerRadius(113),Padding=new Thickness(3),
            Background=new LinearGradientBrush{StartPoint=RelativePoint.TopLeft,EndPoint=RelativePoint.BottomRight,
                GradientStops={new GradientStop(Color.Parse("#FAC6DC"),0),new GradientStop(Color.Parse("#AC8CFF"),.55),new GradientStop(Color.Parse("#ACF7D8"),1)}},
            Child=new Border{Background=dialog.Background,Padding=new Thickness(5),CornerRadius=new CornerRadius(110),Child=face}};
        body.Children.Add(ring);
        var zoom=new Slider{Minimum=1,Maximum=4,SmallChange=.1,LargeChange=.25,Value=1,Width=250};
        Avalonia.Automation.AutomationProperties.SetName(zoom,L("Масштаб","Zoom"));
        var zoomRow=Row();zoomRow.HorizontalAlignment=HorizontalAlignment.Center;
        zoomRow.Children.Add(Text("−",22));zoomRow.Children.Add(zoom);zoomRow.Children.Add(Text("+",20));
        body.Children.Add(zoomRow);
        var status=Text("");status.MinHeight=36;
        AvatarPhoto? photo=null;
        AvatarFrame? frame=null;
        ImageBrush? brush=null;
        Point? anchor=null;
        Button reset=null!;
        reset=Button(L("Вернуть Ехидну","Restore Echidna"),()=>Select(null));
        var pick=Button(L("Выбрать фото…","Choose photo…"),()=>_=Pick());
        pick.HorizontalAlignment=HorizontalAlignment.Left;
        body.Children.Add(Pair(pick,reset));
        body.Children.Add(status);
        var footer=Row();footer.HorizontalAlignment=HorizontalAlignment.Right;
        var cancel=Button(L("Отмена","Cancel"),dialog.Close);cancel.IsCancel=true;footer.Children.Add(cancel);
        var save=Button(L("Сохранить","Save"),Apply,true);save.IsDefault=true;footer.Children.Add(save);
        body.Children.Add(footer);

        void Note(string? error=null){
            status.Text=error??L("JPG или PNG до 25 МБ. Фото останется на этом компьютере.","JPG or PNG up to 25 MB. Your photo stays on this computer.");
            status.Foreground=B(error==null?"#C8BFD8":"#FFAEBA");
        }
        void PaintFrame(double dx=0,double dy=0){
            if(photo==null||frame==null||brush==null)return;
            frame.Update(zoom.Value,dx,dy);
            brush.SourceRect=new RelativeRect((double)frame.X/photo.Width,(double)frame.Y/photo.Height,
                (double)frame.Side/photo.Width,(double)frame.Side/photo.Height,RelativeUnit.Relative);
        }
        void Select(AvatarPhoto? next){
            var bitmap=next==null?null:Decode(next);
            photo=next;frame=next==null?null:new AvatarFrame(next);
            brush=bitmap==null?null:new ImageBrush(bitmap){Stretch=Stretch.Fill};
            face.Background=brush??Original();
            track(bitmap);
            zoom.Value=1;zoom.IsEnabled=reset.IsEnabled=next!=null;
            face.Cursor=next==null?null:new Cursor(StandardCursorType.SizeAll);
            PaintFrame();Note();
        }
        zoom.PropertyChanged+=(_,e)=>{if(e.Property==Slider.ValueProperty)PaintFrame();};
        face.PointerPressed+=(_,e)=>{
            if(frame==null||!e.GetCurrentPoint(face).Properties.IsLeftButtonPressed)return;
            e.Pointer.Capture(face);anchor=e.GetPosition(face);
        };
        face.PointerMoved+=(_,e)=>{
            if(anchor is not {} start)return;
            var now=e.GetPosition(face);anchor=now;
            PaintFrame((now.X-start.X)/face.Bounds.Width,(now.Y-start.Y)/face.Bounds.Height);
        };
        face.PointerReleased+=(_,e)=>{anchor=null;e.Pointer.Capture(null);};
        face.PointerCaptureLost+=(_,_)=>anchor=null;
        face.PointerWheelChanged+=(_,e)=>{if(frame!=null)zoom.Value=Math.Clamp(zoom.Value+.15*Math.Sign(e.Delta.Y),1,4);};
        async Task Pick(){
            try{
                var files=await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{
                    Title=L("Выбрать фото","Choose photo"),AllowMultiple=false,
                    FileTypeFilter=new[]{new FilePickerFileType("JPEG, PNG"){Patterns=new[]{"*.jpg","*.jpeg","*.png"},
                        AppleUniformTypeIdentifiers=new[]{"public.jpeg","public.png"}}}});
                if(files.Count==0)return;
                body.IsEnabled=false;
                using var item=files[0];
                await using var stream=await item.OpenReadAsync();
                var loaded=await Task.Run(()=>AvatarPhoto.Read(stream));
                if(dialog.IsVisible)Select(loaded);
            }catch{Note(L("Не удалось открыть фото. Выберите JPG или PNG до 25 МБ и 40 Мп.","Cannot open photo. Choose a JPG or PNG up to 25 MB and 40 MP."));}
            finally{body.IsEnabled=true;}
        }
        void Apply(){
            Bitmap? bitmap=null;
            try{
                var next=photo?.Crop(frame!);
                bitmap=next==null?null:Decode(next);
                if(!App.Smoke)AvatarPhoto.Save(Options.Home,next);
                var old=custom;custom=bitmap;bitmap=null;avatar=next;
                avatarFace.Background=CurrentPhoto();old?.Dispose();
                dialog.Close();
            }catch{bitmap?.Dispose();Note(L("Не удалось сохранить фото. Проверьте доступ к папке приложения.","Cannot save photo. Check access to the application folder."));}
        }
        Select(avatar);
        return dialog;
    }
}
