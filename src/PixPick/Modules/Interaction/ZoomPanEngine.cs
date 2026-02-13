using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32.SafeHandles;

namespace PixPick.Modules.Interaction;

public sealed class ZoomPanEngine
{
    private const double MinScale = 1.0;
    private const double MaxScale = 20.0;
    private const double ClickZoomScale = 8.0;

    private readonly FrameworkElement _viewport;
    private readonly Image _image;
    private readonly MatrixTransform _transform = new();
    private readonly List<SafeCursorHandle> _cursorHandles = [];
    private readonly Cursor _zoomInCursor;
    private readonly Cursor _zoomOutCursor;
    private readonly Cursor _grabCursor;

    private bool _isRightDragging;
    private Point _lastDragPoint;

    public ZoomPanEngine(FrameworkElement viewport, Image image)
    {
        _viewport = viewport;
        _image = image;
        _image.RenderTransform = _transform;
        _image.RenderTransformOrigin = new Point(0, 0);
        _zoomInCursor = LoadCursorFromAssets("zoomin.cur", Cursors.Cross);
        _zoomOutCursor = LoadCursorFromAssets("zoomout.cur", Cursors.UpArrow);
        _grabCursor = LoadCursorFromAssets("grab.cur", Cursors.Hand);
        _image.Cursor = _zoomInCursor;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);

        _image.MouseWheel += ImageOnMouseWheel;
        _image.MouseRightButtonDown += ImageOnMouseRightButtonDown;
        _image.MouseRightButtonUp += ImageOnMouseRightButtonUp;
        _image.MouseMove += ImageOnMouseMove;
        _image.MouseLeftButtonDown += ImageOnMouseLeftButtonDown;
        _image.MouseEnter += ImageOnMouseEnter;
        _image.MouseLeave += ImageOnMouseLeave;
    }

    public void Reset()
    {
        _transform.Matrix = Matrix.Identity;
        _isRightDragging = false;
        UpdateCursorForHover(isInsideImage: true);
    }

    private void ImageOnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var matrix = _transform.Matrix;
        var currentScale = matrix.M11;
        var anchor = GetClampedImagePoint(e.GetPosition(_image));

        if (Math.Abs(currentScale - MinScale) < 0.05)
        {
            var ratio = ClickZoomScale / Math.Max(0.0001, currentScale);
            matrix = ScaleAroundAnchor(matrix, anchor, ratio);
        }
        else
        {
            matrix = Matrix.Identity;
        }

        _transform.Matrix = matrix;
        UpdateCursorForHover(isInsideImage: true);
        e.Handled = true;
    }

    private void ImageOnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var matrix = _transform.Matrix;
        var currentScale = matrix.M11;
        var deltaScale = 1.0 + e.Delta / 1000.0;
        var targetScale = MathCompat.Clamp(currentScale * deltaScale, MinScale, MaxScale);
        var ratio = targetScale / Math.Max(0.0001, currentScale);

        var anchor = GetClampedImagePoint(e.GetPosition(_image));
        matrix = ScaleAroundAnchor(matrix, anchor, ratio);
        _transform.Matrix = matrix;
        UpdateCursorForHover(isInsideImage: true);

        e.Handled = true;
    }

    private void ImageOnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isRightDragging = true;
        _lastDragPoint = e.GetPosition(_viewport);
        _image.CaptureMouse();
        _image.Cursor = _grabCursor;
        e.Handled = true;
    }

    private void ImageOnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isRightDragging = false;
        _image.ReleaseMouseCapture();
        UpdateCursorForHover(isInsideImage: true);
        e.Handled = true;
    }

    private void ImageOnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isRightDragging)
        {
            return;
        }

        var currentPoint = e.GetPosition(_viewport);
        var delta = currentPoint - _lastDragPoint;

        var matrix = _transform.Matrix;
        matrix.Translate(delta.X, delta.Y);
        _transform.Matrix = matrix;

        _lastDragPoint = currentPoint;
        e.Handled = true;
    }

    private static Matrix ScaleAroundAnchor(Matrix matrix, Point anchorInImageControl, double scale)
    {
        matrix.ScaleAt(scale, scale, anchorInImageControl.X, anchorInImageControl.Y);
        return matrix;
    }

    private void ImageOnMouseEnter(object sender, MouseEventArgs e)
    {
        UpdateCursorForHover(isInsideImage: true);
    }

    private void ImageOnMouseLeave(object sender, MouseEventArgs e)
    {
        UpdateCursorForHover(isInsideImage: false);
    }

    private void UpdateCursorForHover(bool isInsideImage)
    {
        if (_isRightDragging)
        {
            _image.Cursor = _grabCursor;
            return;
        }

        _image.Cursor = isInsideImage ? GetZoomCursorForCurrentScale() : Cursors.Arrow;
    }

    private Cursor GetZoomCursorForCurrentScale()
    {
        var currentScale = _transform.Matrix.M11;
        return currentScale > MinScale + 0.05 ? _zoomOutCursor : _zoomInCursor;
    }

    private Cursor LoadCursorFromAssets(string fileName, Cursor fallback)
    {
        try
        {
            var cursorPath = Path.Combine(AppContext.BaseDirectory, "assets", fileName);
            if (!File.Exists(cursorPath))
            {
                return fallback;
            }

            var cursorWidth = GetSystemMetricOrDefault(NativeMethods.SM_CXCURSOR, 32);
            var cursorHeight = GetSystemMetricOrDefault(NativeMethods.SM_CYCURSOR, 32);
            var nativeCursor = NativeMethods.LoadImage(
                IntPtr.Zero,
                cursorPath,
                NativeMethods.IMAGE_CURSOR,
                cursorWidth,
                cursorHeight,
                NativeMethods.LR_LOADFROMFILE);

            if (nativeCursor != IntPtr.Zero)
            {
                var handle = new SafeCursorHandle(nativeCursor);
                _cursorHandles.Add(handle);
                return CursorInteropHelper.Create(handle);
            }

            using var stream = File.OpenRead(cursorPath);
            return new Cursor(stream);
        }
        catch
        {
            return fallback;
        }
    }

    private static int GetSystemMetricOrDefault(int index, int fallback)
    {
        var value = NativeMethods.GetSystemMetrics(index);
        return value > 0 ? value : fallback;
    }

    private Point GetClampedImagePoint(Point pointInImageControl)
    {
        var contentRect = GetDisplayedContentRect();
        if (contentRect.IsEmpty)
        {
            return pointInImageControl;
        }

        var maxX = Math.Max(contentRect.Left, contentRect.Right - 0.001);
        var maxY = Math.Max(contentRect.Top, contentRect.Bottom - 0.001);
        var x = MathCompat.Clamp(pointInImageControl.X, contentRect.Left, maxX);
        var y = MathCompat.Clamp(pointInImageControl.Y, contentRect.Top, maxY);
        return new Point(x, y);
    }

    private Rect GetDisplayedContentRect()
    {
        if (_image.Source is null)
        {
            return Rect.Empty;
        }

        var controlWidth = _image.ActualWidth;
        var controlHeight = _image.ActualHeight;
        if (controlWidth <= 0 || controlHeight <= 0)
        {
            return Rect.Empty;
        }

        var imageWidth = _image.Source.Width;
        var imageHeight = _image.Source.Height;
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return new Rect(0, 0, controlWidth, controlHeight);
        }

        var scale = Math.Min(controlWidth / imageWidth, controlHeight / imageHeight);
        var displayedWidth = imageWidth * scale;
        var displayedHeight = imageHeight * scale;
        var offsetX = (controlWidth - displayedWidth) / 2.0;
        var offsetY = (controlHeight - displayedHeight) / 2.0;

        return new Rect(offsetX, offsetY, displayedWidth, displayedHeight);
    }

    private static class NativeMethods
    {
        public const uint IMAGE_CURSOR = 2;
        public const uint LR_LOADFROMFILE = 0x0010;
        public const int SM_CXCURSOR = 13;
        public const int SM_CYCURSOR = 14;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr LoadImage(
            IntPtr hInst,
            string lpszName,
            uint uType,
            int cxDesired,
            int cyDesired,
            uint fuLoad);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyCursor(IntPtr hCursor);
    }

    private sealed class SafeCursorHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeCursorHandle(IntPtr handle)
            : base(true)
        {
            SetHandle(handle);
        }

        protected override bool ReleaseHandle()
        {
            return NativeMethods.DestroyCursor(handle);
        }
    }
}

