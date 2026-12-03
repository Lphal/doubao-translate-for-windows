using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DoubaoTranslateCore;

namespace DoubaoTranslate.Controls;

/// <summary>
/// 翻译服务品牌图标，对应 Mac 版的 ProviderBadge / BrandIcon：
/// 火山 logo 与豆包头像取自应用内资源，微软四色方块按插件内联 SVG 的坐标与色值绘制。
/// </summary>
public sealed class ProviderBadge : FrameworkElement
{
    public static readonly DependencyProperty ServiceProperty = DependencyProperty.Register(
        nameof(Service),
        typeof(TranslationService),
        typeof(ProviderBadge),
        new FrameworkPropertyMetadata(
            TranslationService.Doubao,
            FrameworkPropertyMetadataOptions.AffectsRender));

    private static ImageSource? huoshanLogo;

    private static ImageSource? doubaoAvatar;

    public ProviderBadge()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public TranslationService Service
    {
        get => (TranslationService)GetValue(ServiceProperty);
        set => SetValue(ServiceProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var bounds = new Rect(RenderSize);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        switch (Service)
        {
            case TranslationService.Huoshan:
                drawingContext.DrawImage(LoadLogo(ref huoshanLogo, "huoshan_logo.png", 64), bounds);
                break;
            case TranslationService.Doubao:
                // 豆包头像裁成圆形，与插件一致。
                drawingContext.PushClip(new EllipseGeometry(bounds));
                drawingContext.DrawImage(LoadLogo(ref doubaoAvatar, "doubao_avatar.png", 80), bounds);
                drawingContext.Pop();
                break;
            case TranslationService.Microsoft:
                DrawMicrosoftLogo(drawingContext, bounds);
                break;
        }
    }

    /// <summary>
    /// 微软四色方块：viewBox 24×24，方块边长 6.489，
    /// 左上角起点 (4.871, 4.871) / (12.641, 4.871)，右上绿色、右下黄色。
    /// </summary>
    private static void DrawMicrosoftLogo(DrawingContext drawingContext, Rect bounds)
    {
        var scale = Math.Min(bounds.Width, bounds.Height) / 24.0;
        var offsetX = bounds.X + (bounds.Width - 24 * scale) / 2;
        var offsetY = bounds.Y + (bounds.Height - 24 * scale) / 2;
        const double side = 6.489;

        drawingContext.PushTransform(new TranslateTransform(offsetX, offsetY));
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF2, 0x50, 0x22)), null, new Rect(4.871, 4.871, side, side));
        drawingContext.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x7F, 0xBA, 0x00)), null, new Rect(12.641, 4.871, side, side));
        drawingContext.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x00, 0xA4, 0xEF)), null, new Rect(4.871, 12.640, side, side));
        drawingContext.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xFF, 0xB9, 0x00)), null, new Rect(12.641, 12.640, side, side));
        drawingContext.Pop();
        drawingContext.Pop();
    }

    private static ImageSource LoadLogo(ref ImageSource? cache, string fileName, int decodePixelWidth)
    {
        if (cache is not null)
        {
            return cache;
        }

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri($"pack://application:,,,/DoubaoTranslate;component/Assets/{fileName}");
        bitmap.DecodePixelWidth = decodePixelWidth;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bitmap.EndInit();
        bitmap.Freeze();
        cache = bitmap;
        return bitmap;
    }
}
