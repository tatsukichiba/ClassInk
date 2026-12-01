using System.Windows;
using System.Windows.Media.Imaging;
using ClassInk.Core;

namespace ClassInk.App.Controls;

public static class CanvasRegions
{
    public static Rect FromDrag(Point start, Point end, Rect limit, bool square)
    {
        start.X = Math.Clamp(start.X, limit.Left, limit.Right); start.Y = Math.Clamp(start.Y, limit.Top, limit.Bottom);
        end.X = Math.Clamp(end.X, limit.Left, limit.Right); end.Y = Math.Clamp(end.Y, limit.Top, limit.Bottom);
        if (square)
        {
            var dx = end.X-start.X; var dy = end.Y-start.Y;
            var length = Math.Max(Math.Abs(dx), Math.Abs(dy));
            length = Math.Min(length, dx < 0 ? start.X-limit.Left : limit.Right-start.X);
            length = Math.Min(length, dy < 0 ? start.Y-limit.Top : limit.Bottom-start.Y);
            end = new Point(start.X + (dx < 0 ? -length : length), start.Y + (dy < 0 ? -length : length));
        }
        return new Rect(start, end);
    }
    public static Int32Rect PixelBounds(Rect region, Rect displayedBounds, int pixelWidth, int pixelHeight)
    {
        region.Intersect(displayedBounds);
        if (region.IsEmpty || region.Width <= 0 || region.Height <= 0 || displayedBounds.Width <= 0 || displayedBounds.Height <= 0 || pixelWidth <= 0 || pixelHeight <= 0)
            throw new ArgumentException("切り取る範囲をドラッグして選択してください。");
        var x = Math.Clamp((int)Math.Floor((region.Left-displayedBounds.Left)/displayedBounds.Width*pixelWidth),0,pixelWidth-1);
        var y = Math.Clamp((int)Math.Floor((region.Top-displayedBounds.Top)/displayedBounds.Height*pixelHeight),0,pixelHeight-1);
        var right = Math.Clamp((int)Math.Ceiling((region.Right-displayedBounds.Left)/displayedBounds.Width*pixelWidth),x+1,pixelWidth);
        var bottom = Math.Clamp((int)Math.Ceiling((region.Bottom-displayedBounds.Top)/displayedBounds.Height*pixelHeight),y+1,pixelHeight);
        return new Int32Rect(x,y,right-x,bottom-y);
    }
    public static BitmapSource Crop(BitmapSource source, Rect region, Rect displayedBounds)
    {
        var bitmap = new CroppedBitmap(source,PixelBounds(region,displayedBounds,source.PixelWidth,source.PixelHeight));
        bitmap.Freeze(); return bitmap;
    }
    public static (byte[] Bytes,Rect Bounds) CropImage(ImageObject image,byte[] bytes,Rect region)
    {
        var source=NoteEditor.Decode(bytes);
        var pixels=PixelBounds(region,new Rect(image.X,image.Y,image.Width,image.Height),source.PixelWidth,source.PixelHeight);
        var bitmap=new CroppedBitmap(source,pixels);
        var bounds=new Rect(image.X+pixels.X/(double)source.PixelWidth*image.Width,image.Y+pixels.Y/(double)source.PixelHeight*image.Height,
            pixels.Width/(double)source.PixelWidth*image.Width,pixels.Height/(double)source.PixelHeight*image.Height);
        return (NoteEditor.EncodePng(bitmap),bounds);
    }
}
