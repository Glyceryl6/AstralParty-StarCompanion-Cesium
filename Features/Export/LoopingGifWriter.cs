#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace StarCompanion.Features {
    /// <summary>
    /// GIF89a：透明索引 0、局部调色板、逐帧 LZW、NETSCAPE2.0 无限循环。
    /// 不依赖 System.Drawing、外置编码器、P/Invoke 或保存全部 RGBA 帧。
    /// </summary>
    internal sealed class LoopingGifWriter : IDisposable {
        private const int HistogramSize = 32768;
        private readonly BinaryWriter _out;
        // 输入为固定取景画布；输出 GIF 逻辑画布由所有可见帧的像素并集决定。
        private readonly int _width, _height;
        private readonly long _headerOffset;
        private readonly List<FrameOffset> _frameOffsets = new List<FrameOffset>();
        private int _minX, _minY, _maxX = -1, _maxY = -1;
        internal int OutputWidth { get; private set; }
        internal int OutputHeight { get; private set; }
        private bool _finished;

        private struct FrameRect {
            internal int X, Y, Width, Height; // GIF 左上坐标，宽高不含额外边距
            internal bool Visible;
        }
        private struct FrameOffset {
            internal long Position;
            internal FrameRect Rect;
        }
        // 所有量化工作区由编码器持有并复用；不为每个颜色桶、每帧创建大量对象。
        private readonly int[] _count = new int[HistogramSize];
        private readonly int[] _red = new int[HistogramSize];
        private readonly int[] _green = new int[HistogramSize];
        private readonly int[] _blue = new int[HistogramSize];
        private readonly int[] _keys = new int[HistogramSize];
        private readonly int[] _scratch = new int[HistogramSize];
        private readonly int[] _sortCounts = new int[32], _sortOffsets = new int[32];
        private readonly ColorBox[] _boxes = new ColorBox[255];
        private readonly byte[] _palette = new byte[768], _map = new byte[HistogramSize];
        private byte[] _indices = Array.Empty<byte>();
        private readonly Dictionary<int,int> _dictionary = new Dictionary<int,int>();
        private readonly byte[] _block = new byte[255];

        internal LoopingGifWriter(Stream output, int width, int height) {
            GifExportPlan.CheckDimensions(width, height);
            if (!output.CanWrite || !output.CanSeek)
                throw new ArgumentException("GIF 输出流必须支持写入和定位");
            _width = width; _height = height;
            _minX = width; _minY = height;
            _headerOffset = output.Position;
            _out = new BinaryWriter(output, Encoding.UTF8, true);
            _out.Write(Encoding.ASCII.GetBytes("GIF89a"));
            Word(width); Word(height);
            // 两色全局背景表（索引 0），每帧另外使用局部 256 色表。
            _out.Write(new byte[] { 0xF0, 0, 0, 0, 0, 0, 0, 0, 0 });
            _out.Write(new byte[] { 0x21, 0xFF, 11 });
            _out.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            _out.Write(new byte[] { 3, 1, 0, 0, 0 });
        }
        private void Word(int n) => _out.Write((ushort)n);

        internal bool AddFrame(byte[] rgba, int delayCs) {
            if (_finished || rgba.Length != _width * _height * 4)
                throw new InvalidOperationException("GIF 帧尺寸不一致");
            FrameRect rect = MeasureFrame(rgba);
            if (rect.Visible) {
                _minX = Math.Min(_minX, rect.X); _minY = Math.Min(_minY, rect.Y);
                _maxX = Math.Max(_maxX, rect.X + rect.Width - 1);
                _maxY = Math.Max(_maxY, rect.Y + rect.Height - 1);
            }
            int count = rect.Width * rect.Height;
            if (_indices.Length < count) _indices = new byte[count];
            Quantize(rgba, rect);
            // disposal=2，透明索引=0；每帧只有实际内容矩形，上一帧区域会被清除。
            // 暂以取景坐标写入，Finish 再统一平移到裁剪后的逻辑画布坐标。
            _out.Write(new byte[] { 0x21, 0xF9, 4, 0x09 });
            Word(Math.Max(1, Math.Min(65535, delayCs)));
            _out.Write(new byte[] { 0, 0, 0x2C });
            _frameOffsets.Add(new FrameOffset { Position = _out.BaseStream.Position, Rect = rect });
            Word(rect.X); Word(rect.Y); Word(rect.Width); Word(rect.Height);
            _out.Write((byte)0x87);
            _out.Write(_palette);
            _out.Write((byte)8);
            WriteLzw(count);
            return rect.Visible;
        }

        private FrameRect MeasureFrame(byte[] rgba) {
            int x0 = _width, y0 = _height, x1 = -1, y1 = -1;
            // 与量化器使用同一透明阈值，避免把 GIF 无法显示的低 Alpha 噪点算入外框。
            // Unity 数据从左下起，GIF Image Descriptor 从左上起。
            for (int y = 0; y < _height; y++) for (int x = 0; x < _width; x++) {
                if (rgba[(y * _width + x) * 4 + 3] < 128) continue;
                int top = _height - 1 - y;
                x0 = Math.Min(x0, x); y0 = Math.Min(y0, top);
                x1 = Math.Max(x1, x); y1 = Math.Max(y1, top);
            }
            // 全透明帧仍然保留其播放时间，用一个透明像素表示，绝不扩大联合边界。
            return x1 < x0 ? new FrameRect { Width = 1, Height = 1 } :
                new FrameRect { X = x0, Y = y0, Width = x1 - x0 + 1, Height = y1 - y0 + 1, Visible = true };
        }

        private struct ColorBox {
            internal int Start, Length, Axis, Range, Weight;
        }
        private static int Component(int key, int axis) =>
            axis == 0 ? key >> 10 : axis == 1 ? (key >> 5) & 31 : key & 31;
        private static int Key(byte[] rgba, int p) =>
            ((rgba[p] >> 3) << 10) | ((rgba[p+1] >> 3) << 5) | (rgba[p+2] >> 3);

        private ColorBox MeasureBox(int start, int length) {
            var result = new ColorBox { Start = start, Length = length };
            int r0=31,g0=31,b0=31,r1=0,g1=0,b1=0;
            for (int i=start; i<start+length; i++) {
                int k=_keys[i]; result.Weight += _count[k];
                int r=Component(k,0), g=Component(k,1), b=Component(k,2);
                r0=Math.Min(r0,r); r1=Math.Max(r1,r);
                g0=Math.Min(g0,g); g1=Math.Max(g1,g);
                b0=Math.Min(b0,b); b1=Math.Max(b1,b);
            }
            result.Range=r1-r0;
            if (g1-g0>result.Range) { result.Axis=1; result.Range=g1-g0; }
            if (b1-b0>result.Range) { result.Axis=2; result.Range=b1-b0; }
            return result;
        }

        // 5 位通道只需 32 个桶；计数排序避免为每次中位切分分配比较器和临时列表。
        private void SortBox(ColorBox box) {
            Array.Clear(_sortCounts,0,_sortCounts.Length);
            int end=box.Start+box.Length;
            for (int i=box.Start;i<end;i++) _sortCounts[Component(_keys[i],box.Axis)]++;
            int offset=box.Start;
            for (int i=0;i<32;i++) { _sortOffsets[i]=offset; offset+=_sortCounts[i]; }
            for (int i=box.Start;i<end;i++) {
                int k=_keys[i]; _scratch[_sortOffsets[Component(k,box.Axis)]++]=k;
            }
            Array.Copy(_scratch,box.Start,_keys,box.Start,box.Length);
        }

        // 加权中位切分：最多 255 个非透明色。GIF 不支持半透明 Alpha，
        // 小于 128 的像素使用透明索引；其他像素保留恢复后的 RGB。
        private void Quantize(byte[] rgba, FrameRect rect) {
            Array.Clear(_count,0,_count.Length);
            int unique=0;
            for (int y=0;y<rect.Height;y++) for (int x=0;x<rect.Width;x++) {
                int p=((_height-1-rect.Y-y)*_width+rect.X+x)*4;
                if (!rect.Visible || rgba[p+3]<128) continue;
                int k=Key(rgba,p);
                if (_count[k]==0) {
                    _keys[unique++]=k;
                    _red[k]=_green[k]=_blue[k]=0;
                }
                _count[k]++; _red[k]+=rgba[p]; _green[k]+=rgba[p+1]; _blue[k]+=rgba[p+2];
            }
            int boxCount=0;
            if (unique>0) _boxes[boxCount++]=MeasureBox(0,unique);
            while (boxCount<255) {
                int pick=-1; long score=-1;
                for (int i=0;i<boxCount;i++) {
                    ColorBox box=_boxes[i];
                    long value=(long)box.Range*box.Weight;
                    if (box.Length>1 && value>score) { score=value; pick=i; }
                }
                if (pick<0) break;
                ColorBox selected=_boxes[pick];
                SortBox(selected);
                int mid=0,sum=0;
                while (mid<selected.Length-1 && sum<selected.Weight/2) {
                    sum+=_count[_keys[selected.Start+mid]]; mid++;
                }
                mid=Math.Max(1,Math.Min(selected.Length-1,mid));
                _boxes[pick]=MeasureBox(selected.Start,mid);
                _boxes[boxCount++]=MeasureBox(selected.Start+mid,selected.Length-mid);
            }
            Array.Clear(_palette,0,_palette.Length);
            for (int i=0;i<boxCount;i++) {
                ColorBox box=_boxes[i]; long r=0,g=0,b=0;
                for (int j=box.Start;j<box.Start+box.Length;j++) {
                    int k=_keys[j]; r+=_red[k]; g+=_green[k]; b+=_blue[k]; _map[k]=(byte)(i+1);
                }
                int p=(i+1)*3;
                _palette[p]=(byte)(r/box.Weight);
                _palette[p+1]=(byte)(g/box.Weight);
                _palette[p+2]=(byte)(b/box.Weight);
            }
            // Unity 像素从左下开始，GIF 从左上开始。
            for (int y=0;y<rect.Height;y++) for (int x=0;x<rect.Width;x++) {
                int p=((_height-1-rect.Y-y)*_width+rect.X+x)*4;
                _indices[y*rect.Width+x]=!rect.Visible||rgba[p+3]<128?(byte)0:_map[Key(rgba,p)];
            }
        }

        // 固定 9 位 LZW：在字典增长至 512 前清空，避免位宽切换边界。
        // 保留前缀压缩，255 字节块直接写入流，不累积全部压缩数据。
        private void WriteLzw(int countPixels) {
            _dictionary.Clear();
            int count=0,bits=0,buffer=0;
            void Byte(int b) {
                _block[count++]=(byte)b;
                if (count==255) { _out.Write((byte)count); _out.Write(_block,0,count); count=0; }
            }
            void Code(int code) {
                buffer|=code<<bits; bits+=9;
                while (bits>=8) { Byte(buffer&255); buffer>>=8; bits-=8; }
            }
            int next=258;
            Code(256);
            int prefix=_indices[0];
            for (int i=1;i<countPixels;i++) {
                int value=_indices[i], key=(prefix<<8)|value;
                if (_dictionary.TryGetValue(key,out int found)) { prefix=found; continue; }
                Code(prefix);
                if (next<510) _dictionary.Add(key,next++);
                else { Code(256); _dictionary.Clear(); next=258; }
                prefix=value;
            }
            Code(prefix); Code(257);
            if (bits>0) Byte(buffer&255);
            if (count>0) { _out.Write((byte)count); _out.Write(_block,0,count); }
            _out.Write((byte)0);
        }

        internal void Finish() {
            if (_finished) return;
            if (_maxX < _minX || _maxY < _minY)
                throw new InvalidOperationException("导出结果全部透明");
            // 一次性裁剪整段动画共同外框，保留约2%（至少2px）透明边距。
            // 只回填逻辑画布尺寸与每帧坐标，不重采样、不重复编码、不缓存全帧。
            int padding = Math.Max(2, (int)Math.Ceiling(Math.Max(_maxX - _minX + 1, _maxY - _minY + 1) * .02));
            int x = Math.Max(0, _minX - padding), y = Math.Max(0, _minY - padding);
            int right = Math.Min(_width, _maxX + padding + 1), bottom = Math.Min(_height, _maxY + padding + 1);
            OutputWidth = right - x; OutputHeight = bottom - y;
            _out.Write((byte)0x3B); _out.Flush();
            long end = _out.BaseStream.Position;
            _out.BaseStream.Position = _headerOffset + 6;
            Word(OutputWidth); Word(OutputHeight);
            foreach (FrameOffset frame in _frameOffsets) {
                _out.BaseStream.Position = frame.Position;
                Word(frame.Rect.Visible ? frame.Rect.X - x : 0);
                Word(frame.Rect.Visible ? frame.Rect.Y - y : 0);
            }
            _out.Flush(); _out.BaseStream.Position = end;
            _finished=true;
        }
        public void Dispose() => _out.Dispose();
    }
}
