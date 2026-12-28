using System.Runtime.InteropServices;
using DuplexScanPDF.Collection;
using SkiaSharp;

namespace DuplexScanPDF.Shell.UI.Workspace;

internal static partial class PagePixels
{
    // Use the Windows Imaging Component's first-frame decoder for formats that Skia cannot
    // sample during decode. Request only a band of source rows and retain only the reduced bitmap.
    private static unsafe OcrPageImage DecodeReducedForOcr(PageItem page, int sourceWidth, int sourceHeight,
        int maxSide, int orientation, bool region, OcrImageBudget budget, CancellationToken cancel)
    {
        double scale = Math.Min(1, maxSide / (double)Math.Max(sourceWidth, sourceHeight));
        int width = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        int height = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        int stride = checked(sourceWidth * 4);
        int bandHeight = Math.Min(sourceHeight, Math.Max(2, (512 * 1024) / stride));
        int bandBytes = checked(stride * bandHeight);
        budget.Record(4L * width * height + bandBytes + OcrPageImage.RowWorkspace);

        const int RpcChangedMode = unchecked((int)0x80010106);
        int apartment = CoInitializeEx(0, 0); // MTA on the OCR worker thread.
        if (apartment != RpcChangedMode) Marshal.ThrowExceptionForHR(apartment);
        nint factory = 0, decoder = 0, frame = 0, source = 0;
        try
        {
            cancel.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(CoCreateInstance(in WicFactoryClass, 0, 1, in WicFactoryInterface, out factory));
            // IWICImagingFactory::CreateDecoderFromFilename, GENERIC_READ, metadata on demand.
            var open = (delegate* unmanaged[Stdcall]<nint, char*, Guid*, uint, int, nint*, int>)WicMethod(factory, 3);
            fixed (char* path = page.Path)
                Marshal.ThrowExceptionForHR(open(factory, path, null, 0x80000000, 0, &decoder));
            // IWICBitmapDecoder::GetFrame (first frame only).
            var getFrame = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)WicMethod(decoder, 13);
            Marshal.ThrowExceptionForHR(getFrame(decoder, 0, &frame));
            Guid format = region ? WicBgra : WicPremulBgra;
            Marshal.ThrowExceptionForHR(WICConvertBitmapSource(in format, frame, out source));
            // IWICBitmapSource::GetSize and CopyPixels.
            var getSize = (delegate* unmanaged[Stdcall]<nint, int*, int*, int>)WicMethod(source, 3);
            int actualWidth, actualHeight;
            Marshal.ThrowExceptionForHR(getSize(source, &actualWidth, &actualHeight));
            if (actualWidth != sourceWidth || actualHeight != sourceHeight)
                throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
            var copy = (delegate* unmanaged[Stdcall]<nint, WicRect*, int, int, byte*, int>)WicMethod(source, 7);
            var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888,
                region ? SKAlphaType.Unpremul : SKAlphaType.Premul));
            try
            {
                var band = new byte[bandBytes];
                int first = 0, last = -1;
                double stepX = sourceWidth / (double)width, stepY = sourceHeight / (double)height;
                byte* pixels = (byte*)bitmap.GetPixels();
                fixed (byte* buffer = band)
                {
                    for (int y = 0; y < height; y++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        double sy = (y + .5) * stepY - .5;
                        int top = (int)sy, bottom = Math.Min(top + 1, sourceHeight - 1);
                        if (bottom > last)
                        {
                            // Keep one row when interpolating across adjacent bands.
                            bool overlap = top == last;
                            if (overlap) band.AsSpan((last - first) * stride, stride).CopyTo(band);
                            first = top;
                            int rows = Math.Min(bandHeight, sourceHeight - first);
                            int retained = overlap ? 1 : 0;
                            WicRect rect = new(0, first + retained, sourceWidth, rows - retained);
                            Marshal.ThrowExceptionForHR(copy(source, &rect, stride, rect.Height * stride, buffer + retained * stride));
                            last = first + rows - 1;
                        }
                        byte* row = pixels + y * bitmap.RowBytes;
                        byte* a = buffer + (top - first) * stride;
                        byte* b = buffer + (bottom - first) * stride;
                        double v = sy - top;
                        for (int x = 0; x < width; x++)
                        {
                            double sx = (x + .5) * stepX - .5;
                            int left = (int)sx, right = Math.Min(left + 1, sourceWidth - 1);
                            double u = sx - left;
                            for (int c = 0; c < 4; c++)
                            {
                                double upper = a[left * 4 + c] * (1 - u) + a[right * 4 + c] * u;
                                double lower = b[left * 4 + c] * (1 - u) + b[right * 4 + c] * u;
                                row[x * 4 + c] = (byte)Math.Round(upper * (1 - v) + lower * v);
                            }
                        }
                    }
                }
                return new(budget, page, width, height, maxSide, orientation, bitmap.RowBytes, 4,
                    bitmap, null, white: !region, straightAlpha: region);
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }
        finally
        {
            if (source != 0) Marshal.Release(source);
            if (frame != 0) Marshal.Release(frame);
            if (decoder != 0) Marshal.Release(decoder);
            if (factory != 0) Marshal.Release(factory);
            if (apartment >= 0) CoUninitialize();
        }
    }

    private static unsafe nint WicMethod(nint instance, int slot) => (*(nint**)instance)[slot];

    private static readonly Guid WicFactoryClass = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid WicFactoryInterface = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    private static readonly Guid WicBgra = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");
    private static readonly Guid WicPremulBgra = new("6fddc324-4e03-4bfe-b185-3d77768dc910");

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct WicRect(int x, int y, int width, int height)
    {
        public readonly int X = x, Y = y, Width = width, Height = height;
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint concurrencyModel);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [DllImport("windowscodecs.dll", ExactSpelling = true)]
    private static extern int WICConvertBitmapSource(in Guid format, nint source, out nint converted);
}
