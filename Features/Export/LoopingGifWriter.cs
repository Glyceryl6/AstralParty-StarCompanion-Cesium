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
        private readonly int _width, _height;
        private bool _finished;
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
        private readonly byte[] _indices;
        private readonly Dictionary<int,int> _dictionary = new Dictionary<int,int>();
        private readonly byte[] _block = new byte[255];

        internal LoopingGifWriter(Stream output, int width, int height) {
            if (width < 1 || height < 1 || width > 512 || height > 512)
                throw new ArgumentOutOfRangeException();
            _width = width; _height = height;
            _indices = new byte[width * height];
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
            bool visible = Quantize(rgba);
            // disposal=2，透明索引=0；清除上一帧残影。
            _out.Write(new byte[] { 0x21, 0xF9, 4, 0x09 });
            Word(Math.Max(1, Math.Min(65535, delayCs)));
            _out.Write(new byte[] { 0, 0, 0x2C });
            Word(0); Word(0); Word(_width); Word(_height);
            _out.Write((byte)0x87);
            _out.Write(_palette);
            _out.Write((byte)8);
            WriteLzw();
            return visible;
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
        private bool Quantize(byte[] rgba) {
            Array.Clear(_count,0,_count.Length);
            int unique=0;
            for (int p=0;p<rgba.Length;p+=4) {
                if (rgba[p+3]<128) continue;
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
            for (int y=0;y<_height;y++) for (int x=0;x<_width;x++) {
                int p=((_height-1-y)*_width+x)*4;
                _indices[y*_width+x]=rgba[p+3]<128?(byte)0:_map[Key(rgba,p)];
            }
            return unique>0;
        }

        // 固定 9 位 LZW：在字典增长至 512 前清空，避免位宽切换边界。
        // 保留前缀压缩，255 字节块直接写入流，不累积全部压缩数据。
        private void WriteLzw() {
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
            for (int i=1;i<_indices.Length;i++) {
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
            _out.Write((byte)0x3B); _out.Flush(); _finished=true;
        }
        public void Dispose() => _out.Dispose();
    }
}
