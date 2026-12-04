//------------------------------------------------------------------------------
// 文件名   : ClipboardHistory.cs
// 所属项目 : TaskbarWidget.App
// 功能说明 : 剪贴板历史模块。监听系统剪贴板变化，把「文本 / 链接 / 表格 / 文件 / 图片」记录为
//             条目，支持去重、持久化（跨重启保留）以及点击还原到剪贴板。
//             本文件包含四部分：
//               1. ClipboardRecord  —— 单条剪贴板记录（可 JSON 序列化）
//               2. ClipboardStore   —— 落盘文件 clipboard.json 的结构
//               3. ClipboardHistory —— 历史管理（监听、去重、落盘、还原、推送负载）
//               4. 辅助类型         —— 仅消息窗口 ListenerWindow 与 Win32 封装 NativeMethods
//                                   （含直接读取剪贴板 HTML Format 原始字节的接口）
// 备注     : * 全部成员必须在 UI 线程（Dispatcher 线程）调用，监听窗口也创建在该线程
//             * 图片保存到 %LOCALAPPDATA%\TaskbarWidget\Clipboard\{id}.png，
//               缩略图为 {id}.t.png；历史索引保存为 clipboard.json
//             * Id 由内容哈希生成，因此相同内容天然只保留一条
//             * 读取顺序为 文件 → 文字 → 图片：Excel 等复制单元格时会同时提供文字与位图，
//               按文字记录；其中带 HTML 表格的多单元格内容记为表格，另存 HTML Format，
//               还原时文字与 HTML 一并写回，粘回 Excel 仍是表格
// 创建日期 : 2026-12-04
//------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Newtonsoft.Json;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    /// <summary>
    /// 单条剪贴板记录。Kind 取值：text（文本）/ link（链接）/ table（表格）/ file（文件）/ image（图片）。
    /// </summary>
    public sealed class ClipboardRecord
    {
        /// <summary>记录唯一标识：类型前缀 + 内容 SHA-1 前 16 位十六进制。</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>类型：text / link / table / file / image。</summary>
        public string Kind { get; set; } = ClipboardHistory.TextKind;

        /// <summary>文本、链接或表格的文字内容（仅 text / link / table）；表格为单元格以制表符分隔、行以换行分隔的文本。</summary>
        public string Text { get; set; }

        /// <summary>表格的 HTML Format 剪贴板数据，原始字节的 Base64 文本（仅 table）。</summary>
        public string Html { get; set; }

        /// <summary>文件或文件夹的完整路径列表（仅 file）。</summary>
        public List<string> Files { get; set; }

        /// <summary>原始图片文件名（仅 image）。</summary>
        public string ImageFile { get; set; }

        /// <summary>缩略图文件名（仅 image）。</summary>
        public string ThumbnailFile { get; set; }

        /// <summary>图片原始宽度（像素）。</summary>
        public int ImageWidth { get; set; }

        /// <summary>图片原始高度（像素）。</summary>
        public int ImageHeight { get; set; }

        /// <summary>内容大小（字节）：文本与表格的文字取 UTF-8 字节数，图片取 PNG 字节数。</summary>
        public long Size { get; set; }

        /// <summary>最近一次被复制的时间。</summary>
        public DateTime CopiedAt { get; set; }

        /// <summary>累计被复制的次数。</summary>
        public int CopyCount { get; set; } = 1;
    }

    /// <summary>
    /// 剪贴板历史落盘结构（clipboard.json）。
    /// </summary>
    public sealed class ClipboardStore
    {
        /// <summary>是否处于「暂停记录」状态。</summary>
        public bool Paused { get; set; }

        /// <summary>历史记录，索引 0 为最新。</summary>
        public List<ClipboardRecord> Items { get; set; } = new List<ClipboardRecord>();
    }

    /// <summary>
    /// 剪贴板历史管理器：负责监听剪贴板变化、去重排序、落盘、还原以及生成推送给前端的数据。
    /// </summary>
    public sealed class ClipboardHistory : IDisposable
    {
        /// <summary>类型：普通文本。</summary>
        public const string TextKind = "text";

        /// <summary>类型：链接。</summary>
        public const string LinkKind = "link";

        /// <summary>类型：表格（Excel 等复制的单元格区域）。</summary>
        public const string TableKind = "table";

        /// <summary>类型：文件 / 文件夹。</summary>
        public const string FileKind = "file";

        /// <summary>类型：图片。</summary>
        public const string ImageKind = "image";

        /// <summary>历史上限条数。</summary>
        public const int MaxItems = 100;

        private const string PngFormat = "PNG";
        private const string ImageHostPrefix = "https://img.taskbarwidget.local/";
        private const int ThumbnailSize = 112;
        private const int RetryLimit = 6;

        /// <summary>表格 HTML 的大小上限（字节）：超过时只按文本记录，避免历史文件过大。</summary>
        private const int MaxTableHtmlBytes = 1024 * 1024;

        private readonly List<ClipboardRecord> _items = new List<ClipboardRecord>();
        private readonly DispatcherTimer _saveTimer;
        private readonly DispatcherTimer _retryTimer;
        private ListenerWindow _listener;
        private uint _lastSequence;
        private string _selfWriteId;
        private bool _dirty;
        private int _retryCount;
        private bool _disposed;

        /// <summary>历史发生变化（新增、置顶、删除、清空）时触发，在 UI 线程上回调。</summary>
        public event Action Changed;

        /// <summary>是否处于「暂停记录」状态。</summary>
        public bool Paused { get; private set; }

        /// <summary>
        /// 构造函数：创建防抖保存定时器与读取重试定时器，并加载磁盘上的历史。
        /// </summary>
        public ClipboardHistory()
        {
            _saveTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(1.5)
            };
            _saveTimer.Tick += OnSaveTick;

            _retryTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(150)
            };
            _retryTimer.Tick += OnRetryTick;

            Load();
        }

        // ------------------------------------------------------------ 生命周期

        /// <summary>
        /// 开始监听剪贴板（若处于暂停状态则不监听）。
        /// </summary>
        public void Start()
        {
            if (!Paused)
            {
                StartListening();
            }
        }

        /// <summary>
        /// 设置是否暂停记录；暂停时移除监听，恢复时重新挂载监听。
        /// </summary>
        /// <param name="paused">true 表示暂停记录。</param>
        public void SetPaused(bool paused)
        {
            if (Paused == paused)
            {
                return;
            }

            Paused = paused;
            if (paused)
            {
                StopListening();
            }
            else
            {
                StartListening();
            }

            QueueSave();
        }

        /// <summary>
        /// 释放资源：停止监听、停止定时器并立即落盘。
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopListening();
            _saveTimer.Stop();
            _retryTimer.Stop();
            Save();
        }

        // ------------------------------------------------------------ 对外操作

        /// <summary>
        /// 把指定记录重新写回系统剪贴板。
        /// </summary>
        /// <param name="id">记录 Id。</param>
        /// <param name="warning">给用户的提示；null 表示没有需要提示的内容。</param>
        /// <returns>是否写入成功。</returns>
        public bool Restore(string id, out string warning)
        {
            warning = null;
            var record = _items.FirstOrDefault(item => item.Id == id);
            if (record == null)
            {
                warning = "记录不存在";
                return false;
            }

            var data = new Forms.DataObject();
            MemoryStream png = null;
            MemoryStream html = null;
            Bitmap bitmap = null;

            switch (record.Kind)
            {
                case FileKind:
                    BuildFileData(record, data, ref warning);
                    break;

                case TableKind:
                    BuildTableData(record, data, ref html);
                    break;

                case ImageKind:
                    if (!TryBuildImageData(record, data, ref png, ref bitmap, ref warning))
                    {
                        return false;
                    }
                    break;

                default:
                    data.SetText(record.Text ?? string.Empty, Forms.TextDataFormat.UnicodeText);
                    break;
            }

            // 自己写入剪贴板也会触发 WM_CLIPBOARDUPDATE，记下 Id 与序号以便忽略
            _selfWriteId = record.Id;
            try
            {
                Forms.Clipboard.SetDataObject(data, true, 10, 100);
            }
            catch (Exception ex) when (ex is ExternalException || ex is System.Threading.ThreadStateException)
            {
                _selfWriteId = null;
                warning = "剪贴板被占用，请稍后重试";
                AppPaths.Log("clipboard restore: " + ex.Message);
                return false;
            }
            finally
            {
                bitmap?.Dispose();
                png?.Dispose();
                html?.Dispose();
            }

            _lastSequence = NativeMethods.GetClipboardSequenceNumber();
            return true;
        }

        /// <summary>
        /// 删除指定记录（同时删除其图片文件）。
        /// </summary>
        /// <param name="id">记录 Id。</param>
        public void Remove(string id)
        {
            var index = _items.FindIndex(item => item.Id == id);
            if (index < 0)
            {
                return;
            }

            var record = _items[index];
            _items.RemoveAt(index);
            DeleteImageFiles(record);
            QueueSave();
            Changed?.Invoke();
        }

        /// <summary>
        /// 清空全部历史及其图片文件。
        /// </summary>
        public void Clear()
        {
            foreach (var record in _items)
            {
                DeleteImageFiles(record);
            }

            _items.Clear();
            QueueSave();
            Changed?.Invoke();
        }

        /// <summary>
        /// 生成推送给前端的剪贴板数据包。
        /// </summary>
        /// <returns>匿名对象，经 JsonDefaults 序列化后发送。</returns>
        public object BuildPayload()
        {
            return new
            {
                type = "clipboard",
                items = _items.Select(ToItemPayload).ToList(),
                paused = Paused,
                max = MaxItems
            };
        }

        // ------------------------------------------------------------ 监听

        /// <summary>
        /// 创建仅消息窗口并加入系统剪贴板监听列表。
        /// </summary>
        private void StartListening()
        {
            if (_listener != null || _disposed)
            {
                return;
            }

            try
            {
                var listener = new ListenerWindow(OnClipboardUpdated);
                listener.Create();

                // 必须在 Add 之前记下序号：Add 会立刻触发一次通知，序号未变则跳过
                _lastSequence = NativeMethods.GetClipboardSequenceNumber();
                _selfWriteId = null;
                if (!NativeMethods.AddClipboardFormatListener(listener.Handle))
                {
                    AppPaths.Log("clipboard listener: add failed " + Marshal.GetLastWin32Error());
                }

                _listener = listener;
            }
            catch (Exception ex)
            {
                AppPaths.Log("clipboard listener: " + ex.Message);
            }
        }

        /// <summary>
        /// 把监听窗口移出系统剪贴板监听列表并销毁窗口。
        /// </summary>
        private void StopListening()
        {
            var listener = _listener;
            _listener = null;
            if (listener == null)
            {
                return;
            }

            try
            {
                NativeMethods.RemoveClipboardFormatListener(listener.Handle);
            }
            catch (Exception ex)
            {
                AppPaths.Log("clipboard listener: " + ex.Message);
            }

            listener.DestroyHandle();
        }

        /// <summary>
        /// 剪贴板更新通知入口：过滤「加入监听时的立即通知」与「自己还原写入」引起的变化。
        /// </summary>
        private void OnClipboardUpdated()
        {
            if (Paused || _disposed)
            {
                return;
            }

            var sequence = NativeMethods.GetClipboardSequenceNumber();
            if (sequence != 0 && sequence == _lastSequence)
            {
                return;
            }

            _lastSequence = sequence;
            CaptureClipboard();
        }

        // ------------------------------------------------------------ 采集

        /// <summary>
        /// 读取当前剪贴板内容并写入历史；剪贴板被其他程序占用时延时重试。
        /// </summary>
        private void CaptureClipboard()
        {
            ClipboardRecord record;
            try
            {
                record = ReadClipboard();
            }
            catch (ExternalException)
            {
                ScheduleRetry();
                return;
            }
            catch (Exception ex)
            {
                _retryCount = 0;
                AppPaths.Log("clipboard read: " + ex.Message);
                return;
            }

            _retryCount = 0;
            if (record == null)
            {
                return;
            }

            // 自己还原写入的内容：忽略，保证点击复制后列表顺序稳定
            if (_selfWriteId != null)
            {
                var selfId = _selfWriteId;
                _selfWriteId = null;
                if (selfId == record.Id)
                {
                    return;
                }
            }

            if (AddOrTouch(record))
            {
                QueueSave();
                Changed?.Invoke();
            }
        }

        /// <summary>
        /// 安排一次延时重试（多次失败合并为一次重试），超过次数上限则放弃本次内容。
        /// </summary>
        private void ScheduleRetry()
        {
            if (_retryCount >= RetryLimit)
            {
                _retryCount = 0;
                AppPaths.Log("clipboard read: busy, give up");
                return;
            }

            _retryCount++;
            if (_retryTimer.IsEnabled)
            {
                return;
            }

            _retryTimer.Start();
        }

        /// <summary>
        /// 定时器回调：再次尝试读取剪贴板。
        /// </summary>
        private void OnRetryTick(object sender, EventArgs e)
        {
            _retryTimer.Stop();
            if (!Paused && !_disposed)
            {
                CaptureClipboard();
            }
        }

        /// <summary>
        /// 读取当前剪贴板，转换成一条记录。读取顺序：文件 → 文字（文本 / 链接 / 表格）→ 图片。
        /// 文字先于图片：Excel 等复制单元格时会同时提供位图与文字，按文字记录才能保留内容。
        /// </summary>
        /// <returns>可记录时返回记录，否则返回 null。</returns>
        private static ClipboardRecord ReadClipboard()
        {
            var data = Forms.Clipboard.GetDataObject();
            if (data == null)
            {
                return null;
            }

            // 1) 文件 / 文件夹：资源管理器里复制的文件
            if (data.GetDataPresent(Forms.DataFormats.FileDrop, true))
            {
                var dropped = data.GetData(Forms.DataFormats.FileDrop, true) as StringCollection;
                var paths = dropped == null
                    ? new List<string>()
                    : dropped.Cast<string>()
                        .Where(path => !string.IsNullOrWhiteSpace(path))
                        .ToList();

                if (paths.Count > 0)
                {
                    var key = string.Join("\n", paths.Select(path => path.ToUpperInvariant()));
                    return new ClipboardRecord
                    {
                        Id = "f" + Hash(Encoding.UTF8.GetBytes(key)),
                        Kind = FileKind,
                        Files = paths
                    };
                }
            }

            // 2) 文字 / 链接 / 表格（原样保存，忠实还原）
            string text = null;
            if (data.GetDataPresent(Forms.DataFormats.UnicodeText, true))
            {
                text = data.GetData(Forms.DataFormats.UnicodeText, true) as string;
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                return BuildTextRecord(text, ReadTableHtml());
            }

            // 3) 图片：仅在没有文字时记录。优先 PNG 流（保留透明与原始质量），其次位图
            var png = ReadPng(data);
            if (png != null)
            {
                return BuildImageRecord(png);
            }

            if (data.GetDataPresent(Forms.DataFormats.Bitmap, true))
            {
                using (var image = data.GetData(Forms.DataFormats.Bitmap, true) as Image)
                {
                    if (image != null)
                    {
                        using (var buffer = new MemoryStream())
                        {
                            image.Save(buffer, ImageFormat.Png);
                            return BuildImageRecord(buffer.ToArray());
                        }
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// 由剪贴板文字生成记录：带 HTML 表格的多单元格内容记为表格，单行网址记为链接，其余记为文本。
        /// </summary>
        /// <param name="text">剪贴板文字（原样保存）。</param>
        /// <param name="html">HTML Format 原始字节的 Base64 文本；没有可用的 HTML 表格时为 null。</param>
        /// <returns>文本 / 链接 / 表格记录。</returns>
        private static ClipboardRecord BuildTextRecord(string text, string html)
        {
            // 只复制了一个单元格（不含制表符与换行）时没有表格结构，按普通文字处理
            var isTable = html != null && text.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0;
            if (isTable)
            {
                var tableBytes = Encoding.UTF8.GetBytes(text);
                return new ClipboardRecord
                {
                    Id = "g" + Hash(tableBytes),
                    Kind = TableKind,
                    Text = text,
                    Html = html,
                    Size = tableBytes.Length
                };
            }

            var trimmed = text.Trim();
            var isLink = (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                          trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                         trimmed.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) < 0;

            return new ClipboardRecord
            {
                Id = (isLink ? "l" : "t") + Hash(Encoding.UTF8.GetBytes(text)),
                Kind = isLink ? LinkKind : TextKind,
                Text = text,
                Size = Encoding.UTF8.GetByteCount(text)
            };
        }

        /// <summary>
        /// 读取剪贴板 HTML Format 的原始字节；仅当其中包含表格且大小适中时返回，其余情况返回 null。
        /// </summary>
        /// <returns>HTML Format 原始字节的 Base64 文本；没有可用的 HTML 表格时为 null。</returns>
        private static string ReadTableHtml()
        {
            var bytes = ReadClipboardHtmlBytes();
            if (bytes == null || bytes.Length == 0)
            {
                return null;
            }

            // 以原始字节做 Base64 保存，还原时原样写回，不受 HTML 实际编码的影响
            return Encoding.UTF8.GetString(bytes).IndexOf("<table", StringComparison.OrdinalIgnoreCase) >= 0
                ? Convert.ToBase64String(bytes)
                : null;
        }

        /// <summary>
        /// 通过 Win32 读取剪贴板 "HTML Format" 的原始字节。WinForms 对这个格式做了专门处理，
        /// GetData 返回的是解析过的字符串而不是原始数据，而还原时需要原样写回，所以这里直接读取。
        /// </summary>
        /// <returns>原始字节；剪贴板上没有该格式时为 null。</returns>
        /// <exception cref="ExternalException">剪贴板被其他程序占用、打不开时抛出，交给上层的重试机制。</exception>
        private static byte[] ReadClipboardHtmlBytes()
        {
            var format = NativeMethods.RegisterClipboardFormat(Forms.DataFormats.Html);
            if (format == 0 || !NativeMethods.IsClipboardFormatAvailable(format))
            {
                return null;
            }

            if (!NativeMethods.OpenClipboard(IntPtr.Zero))
            {
                throw new ExternalException("剪贴板被占用，无法读取 HTML Format");
            }

            try
            {
                var handle = NativeMethods.GetClipboardData(format);
                if (handle == IntPtr.Zero)
                {
                    return null;
                }

                // 先看大小再取数，过大的内容不占用内存，直接按普通文本处理
                var size = (long)NativeMethods.GlobalSize(handle);
                if (size <= 0 || size > MaxTableHtmlBytes)
                {
                    return null;
                }

                var pointer = NativeMethods.GlobalLock(handle);
                if (pointer == IntPtr.Zero)
                {
                    return null;
                }

                try
                {
                    var bytes = new byte[(int)size];
                    Marshal.Copy(pointer, bytes, 0, bytes.Length);
                    return bytes;
                }
                finally
                {
                    NativeMethods.GlobalUnlock(handle);
                }
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }
        }

        /// <summary>
        /// 从剪贴板数据对象中读取 "PNG" 格式的字节流，并校验 PNG 文件头。
        /// </summary>
        /// <param name="data">剪贴板数据对象。</param>
        /// <returns>PNG 字节数组；不存在或无效时返回 null。</returns>
        private static byte[] ReadPng(Forms.IDataObject data)
        {
            if (!data.GetDataPresent(PngFormat, false))
            {
                return null;
            }

            var stream = data.GetData(PngFormat, false) as Stream;
            if (stream == null)
            {
                return null;
            }

            using (stream)
            {
                var buffer = new MemoryStream();
                try
                {
                    stream.CopyTo(buffer);
                    var bytes = buffer.ToArray();
                    return bytes.Length > 8 &&
                           bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
                        ? bytes
                        : null;
                }
                finally
                {
                    buffer.Dispose();
                }
            }
        }

        /// <summary>
        /// 把 PNG 字节保存为原图与缩略图，并生成图片记录。
        /// </summary>
        /// <param name="png">PNG 字节数组。</param>
        /// <returns>图片记录。</returns>
        private static ClipboardRecord BuildImageRecord(byte[] png)
        {
            Directory.CreateDirectory(AppPaths.ClipboardImageDir);

            string id;
            string imageFile;
            string thumbnailFile;
            int width;
            int height;
            byte[] thumbnailBytes;

            using (var sourceStream = new MemoryStream(png))
            using (var source = new Bitmap(sourceStream))
            {
                width = source.Width;
                height = source.Height;

                var scale = Math.Min(1.0, (double)ThumbnailSize / Math.Max(width, height));
                var thumbWidth = Math.Max(1, (int)Math.Round(width * scale));
                var thumbHeight = Math.Max(1, (int)Math.Round(height * scale));
                using (var thumb = RenderOnWhite(source, thumbWidth, thumbHeight))
                using (var buffer = new MemoryStream())
                {
                    thumb.Save(buffer, ImageFormat.Png);
                    thumbnailBytes = buffer.ToArray();
                }

                id = "i" + Hash(png);
                imageFile = id + ".png";
                thumbnailFile = id + ".t.png";
            }

            var imagePath = Path.Combine(AppPaths.ClipboardImageDir, imageFile);
            if (!File.Exists(imagePath))
            {
                File.WriteAllBytes(imagePath, png);
            }

            File.WriteAllBytes(Path.Combine(AppPaths.ClipboardImageDir, thumbnailFile), thumbnailBytes);

            return new ClipboardRecord
            {
                Id = id,
                Kind = ImageKind,
                ImageFile = imageFile,
                ThumbnailFile = thumbnailFile,
                ImageWidth = width,
                ImageHeight = height,
                Size = png.Length
            };
        }

        /// <summary>
        /// 把源图缩放绘制到新的 24 位位图上（透明区域铺白底，避免边缘出现黑边）。
        /// </summary>
        /// <param name="source">源图。</param>
        /// <param name="width">目标宽度。</param>
        /// <param name="height">目标高度。</param>
        /// <returns>新位图，由调用方负责释放。</returns>
        private static Bitmap RenderOnWhite(Image source, int width, int height)
        {
            var target = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            try
            {
                using (var graphics = Graphics.FromImage(target))
                using (var attributes = new ImageAttributes())
                {
                    graphics.CompositingQuality = CompositingQuality.HighQuality;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.Clear(Color.White);
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    graphics.DrawImage(
                        source,
                        new Rectangle(0, 0, width, height),
                        0, 0, source.Width, source.Height,
                        GraphicsUnit.Pixel,
                        attributes);
                }

                return target;
            }
            catch
            {
                target.Dispose();
                throw;
            }
        }

        // ------------------------------------------------------------ 历史维护

        /// <summary>
        /// 写入一条记录：与最新记录相同则跳过；已存在则移到顶部并累加次数；否则插入顶部。
        /// </summary>
        /// <param name="record">新读取到的记录。</param>
        /// <returns>历史是否发生了变化。</returns>
        private bool AddOrTouch(ClipboardRecord record)
        {
            var now = DateTime.Now;
            var index = _items.FindIndex(item => item.Id == record.Id);
            if (index == 0)
            {
                return false;
            }

            if (index > 0)
            {
                var existing = _items[index];
                existing.CopiedAt = now;
                existing.CopyCount++;
                _items.RemoveAt(index);
                _items.Insert(0, existing);
                return true;
            }

            record.CopiedAt = now;
            record.CopyCount = 1;
            _items.Insert(0, record);

            while (_items.Count > MaxItems)
            {
                var last = _items[_items.Count - 1];
                _items.RemoveAt(_items.Count - 1);
                DeleteImageFiles(last);
            }

            return true;
        }

        /// <summary>
        /// 由表格记录构造剪贴板数据：文字 + HTML Format，粘回 Excel / Word 等仍是表格。
        /// </summary>
        /// <param name="record">表格记录。</param>
        /// <param name="data">剪贴板数据对象。</param>
        /// <param name="html">输出的 HTML 数据流，由调用方在剪贴板写入完成后释放。</param>
        private static void BuildTableData(ClipboardRecord record, Forms.DataObject data, ref MemoryStream html)
        {
            data.SetText(record.Text ?? string.Empty, Forms.TextDataFormat.UnicodeText);

            // 流必须保持存活到剪贴板 flush 完成，由调用方负责释放
            html = new MemoryStream(Convert.FromBase64String(record.Html), false);
            data.SetData(Forms.DataFormats.Html, false, html);
        }

        /// <summary>
        /// 由文件记录构造剪贴板数据：全部存在 → 文件拖放列表 + 路径文本；
        /// 部分存在 → 仅现存文件；全部不存在 → 仅路径文本。
        /// </summary>
        private static void BuildFileData(ClipboardRecord record, Forms.DataObject data, ref string warning)
        {
            var paths = record.Files ?? new List<string>();
            var existing = paths.Where(File.Exists).ToList();
            if (existing.Count == 0)
            {
                data.SetText(string.Join("\n", paths), Forms.TextDataFormat.UnicodeText);
                warning = "文件已不存在，已复制路径";
                return;
            }

            var list = new StringCollection();
            list.AddRange(existing.ToArray());
            data.SetFileDropList(list);
            data.SetText(string.Join("\n", existing), Forms.TextDataFormat.UnicodeText);

            if (existing.Count != paths.Count)
            {
                warning = "部分文件已不存在，已复制现有文件";
            }
        }

        /// <summary>
        /// 由图片记录构造剪贴板数据：PNG 流 + 24 位位图（兼容不接受 PNG 的程序）。
        /// </summary>
        /// <returns>是否构造成功。</returns>
        private static bool TryBuildImageData(
            ClipboardRecord record,
            Forms.DataObject data,
            ref MemoryStream png,
            ref Bitmap bitmap,
            ref string warning)
        {
            var path = Path.Combine(AppPaths.ClipboardImageDir, record.ImageFile ?? string.Empty);
            if (!File.Exists(path))
            {
                warning = "图片文件已丢失";
                return false;
            }

            var bytes = File.ReadAllBytes(path);
            png = new MemoryStream(bytes);
            data.SetData(PngFormat, false, png);

            try
            {
                using (var sourceStream = new MemoryStream(bytes))
                using (var source = new Bitmap(sourceStream))
                {
                    bitmap = RenderOnWhite(source, source.Width, source.Height);
                }
            }
            catch
            {
                png.Dispose();
                png = null;
                bitmap = null;
                warning = "图片读取失败";
                return false;
            }

            // 位图与 PNG 流必须保持存活到剪贴板 flush 完成，由调用方负责释放
            data.SetData(Forms.DataFormats.Bitmap, bitmap);
            return true;
        }

        /// <summary>
        /// 把记录转换成推送给前端的对象。
        /// </summary>
        private static object ToItemPayload(ClipboardRecord item)
        {
            return new
            {
                id = item.Id,
                kind = item.Kind,
                text = item.Text,
                files = item.Files,
                imageUrl = string.IsNullOrEmpty(item.ImageFile) ? null : ImageHostPrefix + item.ImageFile,
                thumbUrl = string.IsNullOrEmpty(item.ThumbnailFile) ? null : ImageHostPrefix + item.ThumbnailFile,
                imageWidth = item.ImageWidth,
                imageHeight = item.ImageHeight,
                size = item.Size,
                copiedAt = item.CopiedAt,
                copyCount = item.CopyCount
            };
        }

        // ------------------------------------------------------------ 持久化

        /// <summary>
        /// 从磁盘加载历史：丢弃图片文件缺失的记录、去重、截断，并清理孤儿图片。
        /// </summary>
        private void Load()
        {
            var loaded = new List<ClipboardRecord>();
            try
            {
                if (File.Exists(AppPaths.ClipboardFile))
                {
                    var store = JsonConvert.DeserializeObject<ClipboardStore>(
                        File.ReadAllText(AppPaths.ClipboardFile),
                        JsonDefaults.Settings);
                    if (store != null)
                    {
                        Paused = store.Paused;
                        if (store.Items != null)
                        {
                            loaded.AddRange(store.Items);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("clipboard load: " + ex.Message);
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in loaded)
            {
                if (item == null || string.IsNullOrEmpty(item.Id) || !seen.Add(item.Id))
                {
                    continue;
                }

                if (item.Kind == ImageKind && !ImageExists(item.ImageFile))
                {
                    continue;
                }

                _items.Add(item);
                if (_items.Count >= MaxItems)
                {
                    break;
                }
            }

            DeleteOrphanImages();
        }

        /// <summary>
        /// 标记历史已修改并重启防抖保存定时器。
        /// </summary>
        private void QueueSave()
        {
            _dirty = true;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        /// <summary>
        /// 防抖定时器回调：执行保存。
        /// </summary>
        private void OnSaveTick(object sender, EventArgs e)
        {
            _saveTimer.Stop();
            Save();
        }

        /// <summary>
        /// 把历史原子写入 clipboard.json。
        /// </summary>
        private void Save()
        {
            if (!_dirty)
            {
                return;
            }

            _dirty = false;
            try
            {
                var json = JsonConvert.SerializeObject(
                    new ClipboardStore { Paused = Paused, Items = _items },
                    JsonDefaults.Settings);
                AppPaths.AtomicWriteAllText(AppPaths.ClipboardFile, json);
            }
            catch (Exception ex)
            {
                _dirty = true;
                AppPaths.Log("clipboard save: " + ex.Message);
            }
        }

        /// <summary>
        /// 判断记录引用的图片文件是否存在。
        /// </summary>
        private static bool ImageExists(string imageFile)
        {
            return !string.IsNullOrEmpty(imageFile) &&
                   File.Exists(Path.Combine(AppPaths.ClipboardImageDir, imageFile));
        }

        /// <summary>
        /// 删除记录关联的原图与缩略图文件。
        /// </summary>
        private static void DeleteImageFiles(ClipboardRecord record)
        {
            if (record == null || record.Kind != ImageKind)
            {
                return;
            }

            TryDeleteFile(record.ImageFile);
            TryDeleteFile(record.ThumbnailFile);
        }

        /// <summary>
        /// 删除剪贴板图片目录中未被任何记录引用的 png 文件。
        /// </summary>
        private void DeleteOrphanImages()
        {
            try
            {
                var directory = AppPaths.ClipboardImageDir;
                if (!Directory.Exists(directory))
                {
                    return;
                }

                var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in _items)
                {
                    if (!string.IsNullOrEmpty(item.ImageFile))
                    {
                        keep.Add(item.ImageFile);
                    }

                    if (!string.IsNullOrEmpty(item.ThumbnailFile))
                    {
                        keep.Add(item.ThumbnailFile);
                    }
                }

                foreach (var file in Directory.GetFiles(directory, "*.png"))
                {
                    if (!keep.Contains(Path.GetFileName(file)))
                    {
                        File.Delete(file);
                    }
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("clipboard cleanup: " + ex.Message);
            }
        }

        /// <summary>
        /// 删除剪贴板图片目录中的指定文件（忽略失败）。
        /// </summary>
        private static void TryDeleteFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return;
            }

            try
            {
                File.Delete(Path.Combine(AppPaths.ClipboardImageDir, fileName));
            }
            catch (Exception ex)
            {
                AppPaths.Log("clipboard delete: " + ex.Message);
            }
        }

        /// <summary>
        /// 计算字节的 SHA-1 摘要，返回前 16 位小写十六进制。
        /// </summary>
        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA1.Create())
            {
                var digest = sha.ComputeHash(bytes);
                var text = new StringBuilder(40);
                foreach (var value in digest)
                {
                    text.Append(value.ToString("x2"));
                }

                return text.ToString(0, 16);
            }
        }
    }

    /// <summary>
    /// 剪贴板监听用的「仅消息」窗口：接收 WM_CLIPBOARDUPDATE 并转发给回调。
    /// </summary>
    internal sealed class ListenerWindow : Forms.NativeWindow
    {
        private const int WmClipboardUpdate = 0x031D;
        private static readonly IntPtr HwndMessage = new IntPtr(-3);

        private readonly Action _onClipboardUpdate;

        /// <summary>
        /// 构造函数。
        /// </summary>
        /// <param name="onClipboardUpdate">剪贴板更新时在创建窗口的线程上回调。</param>
        public ListenerWindow(Action onClipboardUpdate)
        {
            _onClipboardUpdate = onClipboardUpdate;
        }

        /// <summary>
        /// 创建仅消息窗口（HWND_MESSAGE 父窗口，不可见、无输入）。
        /// </summary>
        public void Create()
        {
            var parameters = new Forms.CreateParams();
            parameters.Caption = "TaskbarWidget.ClipboardListener";
            parameters.Parent = HwndMessage;
            CreateHandle(parameters);
        }

        /// <summary>
        /// 窗口过程：拦截剪贴板更新消息。
        /// </summary>
        protected override void WndProc(ref Forms.Message m)
        {
            if (m.Msg == WmClipboardUpdate)
            {
                _onClipboardUpdate();
                return;
            }

            base.WndProc(ref m);
        }
    }

    /// <summary>
    /// 剪贴板相关 Win32 接口封装。
    /// </summary>
    internal static class NativeMethods
    {
        /// <summary>把窗口加入系统剪贴板格式监听列表。</summary>
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool AddClipboardFormatListener(IntPtr hwnd);

        /// <summary>把窗口移出系统剪贴板格式监听列表。</summary>
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        /// <summary>获取剪贴板序号，每次内容变化递增。</summary>
        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();

        /// <summary>注册剪贴板格式并返回格式编号；同名格式已注册时返回现有编号。</summary>
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint RegisterClipboardFormat(string formatName);

        /// <summary>判断剪贴板上是否存在指定格式。</summary>
        [DllImport("user32.dll")]
        public static extern bool IsClipboardFormatAvailable(uint format);

        /// <summary>打开剪贴板；被其他程序占用时失败。</summary>
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool OpenClipboard(IntPtr newOwner);

        /// <summary>关闭剪贴板。</summary>
        [DllImport("user32.dll")]
        public static extern bool CloseClipboard();

        /// <summary>获取剪贴板数据的内存句柄，需 GlobalLock 后才能读取。</summary>
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr GetClipboardData(uint format);

        /// <summary>锁定全局内存句柄并返回数据指针。</summary>
        [DllImport("kernel32.dll")]
        public static extern IntPtr GlobalLock(IntPtr memory);

        /// <summary>解除对全局内存句柄的锁定。</summary>
        [DllImport("kernel32.dll")]
        public static extern bool GlobalUnlock(IntPtr memory);

        /// <summary>获取全局内存句柄的大小（字节）。</summary>
        [DllImport("kernel32.dll")]
        public static extern IntPtr GlobalSize(IntPtr memory);
    }
}
