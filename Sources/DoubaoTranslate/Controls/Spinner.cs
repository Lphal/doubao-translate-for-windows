using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DoubaoTranslate.Controls;

/// <summary>
/// 小型环形加载指示器，对应 Mac 版的 ProgressView().controlSize(.small)。
/// 仅在真正可见时播放动画：划词结果窗是 AllowsTransparency 的分层窗口，
/// 每帧动画都会让整个窗口重新合成，持续旋转会明显占用 GPU。
/// 用低帧率步进动画代替 60fps 平滑旋转，把翻译期间的 GPU 占用降到最低，静止时归零。
/// </summary>
public sealed class Spinner : FrameworkElement
{
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(1.1);

    private const int Steps = 10;

    private readonly RotateTransform rotation = new();

    private bool active;

    private bool animating;

    public Spinner()
    {
        RenderTransform = rotation;
        RenderTransformOrigin = new Point(0.5, 0.5);
        IsHitTestVisible = false;

        Loaded += (_, _) => UpdateAnimation();
        Unloaded += (_, _) => UpdateAnimation();
        IsVisibleChanged += (_, _) => UpdateAnimation();
    }

    /// <summary>
    /// 由所在的“加载中”状态显式开关。不要依赖 IsVisibleChanged 是否被触发：
    /// 分层窗口里只要动画时钟还在走，即使元素已经看起来不可见，整个窗口也会持续重绘。
    /// </summary>
    public void SetActive(bool value)
    {
        if (active == value)
        {
            return;
        }
        active = value;
        UpdateAnimation();
    }

    private void UpdateAnimation()
    {
        var shouldAnimate = active && IsLoaded && IsVisible;
        if (shouldAnimate == animating)
        {
            return;
        }
        animating = shouldAnimate;
        if (shouldAnimate)
        {
            rotation.BeginAnimation(RotateTransform.AngleProperty, CreateAnimation());
        }
        else
        {
            // 停止时钟并回到初始角度；面板收起后不再产生任何渲染帧。
            rotation.BeginAnimation(RotateTransform.AngleProperty, null);
        }
    }

    private static AnimationTimeline CreateAnimation()
    {
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = new Duration(Period),
            RepeatBehavior = RepeatBehavior.Forever,
        };
        for (var index = 0; index < Steps; index++)
        {
            // 离散关键帧只在换帧时触发渲染，比连续旋转少一个数量级的绘制帧。
            animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(
                index * (360.0 / Steps),
                KeyTime.FromTimeSpan(TimeSpan.FromTicks(Period.Ticks * index / Steps))));
        }
        Timeline.SetDesiredFrameRate(animation, Steps);
        return animation;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var width = RenderSize.Width;
        var height = RenderSize.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var radius = Math.Min(width, height) / 2 - 1.8;
        var circumference = 2 * Math.PI * radius;
        // DashStyle 的取值以线宽为单位：留 72% 的弧长，空 28%。
        var pen = new Pen((Brush)Application.Current.FindResource("TextSecondaryBrush"), 1.8)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            DashStyle = new DashStyle(
                new[] { circumference * 0.72 / 1.8, circumference * 0.28 / 1.8 },
                0),
        };

        drawingContext.DrawEllipse(
            null,
            pen,
            new Point(width / 2, height / 2),
            radius,
            radius);
    }
}
