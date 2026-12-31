using System.IO;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightTranslate.App;
using OleData = System.Runtime.InteropServices.ComTypes.IDataObject;

internal static class MarginClipboardChecks
{
    // 让 WPF 经过与外部进程相同的 OLE 格式转换，测试不读写桌面剪贴板。
    private sealed class Transfer(OleData source) : OleData
    {
        public void GetData(ref FORMATETC format, out STGMEDIUM medium) => source.GetData(ref format, out medium);
        public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => source.GetDataHere(ref format, ref medium);
        public int QueryGetData(ref FORMATETC format) => source.QueryGetData(ref format);
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction) => source.EnumFormatEtc(direction);
        public int GetCanonicalFormatEtc(ref FORMATETC i, out FORMATETC o) => source.GetCanonicalFormatEtc(ref i, out o);
        public void SetData(ref FORMATETC f, ref STGMEDIUM m, bool release) => throw new NotSupportedException();
        public int DAdvise(ref FORMATETC f, ADVF mode, IAdviseSink sink, out int id) => throw new NotSupportedException();
        public void DUnadvise(int id) => throw new NotSupportedException();
        public int EnumDAdvise(out IEnumSTATDATA? result) => throw new NotSupportedException();
    }

    internal static void Run(Action<bool, string> check)
    {
        const int width = 126;
        const int height = 87;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 30;
            pixels[i + 1] = 84;
            pixels[i + 2] = 228;
            pixels[i + 3] = 255;
        }
        var bitmap = BitmapSource.Create(width, height, 144, 144, PixelFormats.Bgra32, null, pixels, width * 4);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var buffer = new MemoryStream();
        png.Save(buffer);
        void Test(OleData source, string label)
        {
            var data = new DataObject(new Transfer(source));
            using var batch = MarginImageCodec.Capture(data, true);
            var picture = batch?.Decode().Single();
            check(picture != null, "跨进程格式未读到图片 " + label + " " + string.Join(", ", data.GetFormats(false)));
            var result = NoteThumbnail.Read(picture!.Preview, width, height);
            var converted = new FormatConvertedBitmap(result, PixelFormats.Bgra32, null, 0);
            check(result.PixelWidth == width && result.PixelHeight == height, "不受剪贴板 DPI 影响 " + label);
            var output = new byte[4];
            converted.CopyPixels(new Int32Rect(15, 10, 1, 1), output, 4, 0);
            check(output.SequenceEqual(pixels.Take(4)), "保持颜色 " + label + " " + string.Join(" ", output));
        }
        var wpf = new DataObject();
        wpf.SetImage(bitmap);
        Test(wpf, "CF_BITMAP");
        Test(PlainTextCopy.PicturePackage(buffer.ToArray()), "复制配图并粘回笔记");
        foreach (var name in new[] { "PNG", "image/png" })
        {
            var input = new DataObject();
            input.SetData(name, new MemoryStream(buffer.ToArray(), false));
            Test(input, name);
        }
        var text = new DataObject();
        text.SetText("仅本机保留的笔记");
        check(MarginImageCodec.Capture(new DataObject(new Transfer(text)), true) == null, "正常文字粘贴");
        var root = Directory.CreateDirectory(Path.GetFullPath("artifacts/reading-qa/clipboard")).FullName;
        var file = Path.Combine(root, "带 空格.png");
        File.WriteAllBytes(file, buffer.ToArray());
        var drop = new DataObject();
        drop.SetFileDropList(new System.Collections.Specialized.StringCollection { file });
        Test(drop, "本地图片文件");
    }
}
