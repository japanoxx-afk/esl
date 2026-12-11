using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Esl {
    // 임진록2+ SPR(유형 9) 읽기. 게임 파일은 저장소에 넣지 않고 실행 시 게임 폴더에서 읽습니다.
    // 헤더: type,width,height,frames(uint32) / 1216+4i: 프레임 오프셋 / 3016: 전체 데이터 크기 / 3060: 데이터 시작.
    // 프레임 크기가 width*height면 무압축, 아니면 0xFE n = 투명 n픽셀 RLE.
    public static class Spr {
        const int DataStart=3060,OffsetTable=1216,TotalSize=3016;

        public static Color[] LoadPalette(string path) {
            byte[] p=File.ReadAllBytes(path);
            if(p.Length<768)throw new InvalidDataException("팔레트 크기가 올바르지 않습니다: "+path);
            var colors=new Color[256];
            for(int i=0;i<256;i++)colors[i]=Color.FromArgb(Six(p[i*3]),Six(p[i*3+1]),Six(p[i*3+2]));
            return colors;
        }
        static int Six(byte v) { return Math.Min(255,v*4+(v>>4)); }

        public static int FrameCount(string path) {
            byte[] d=File.ReadAllBytes(path);
            return BitConverter.ToInt32(d,12);
        }

        public static Bitmap LoadFrame(string path,Color[] palette,int frame) {
            byte[] d=File.ReadAllBytes(path);
            if(d.Length<DataStart)throw new InvalidDataException("SPR 헤더가 짧습니다: "+path);
            int w=BitConverter.ToInt32(d,4),h=BitConverter.ToInt32(d,8),n=BitConverter.ToInt32(d,12);
            if(w<=0||h<=0||w>4096||h>4096||n<=0||n>256||frame<0||frame>=n)throw new InvalidDataException("SPR 크기 정보가 올바르지 않습니다: "+path);
            int start=BitConverter.ToInt32(d,OffsetTable+frame*4);
            int end=frame+1<n?BitConverter.ToInt32(d,OffsetTable+(frame+1)*4):BitConverter.ToInt32(d,TotalSize);
            if(n==1&&end==0)end=d.Length-DataStart;
            if(start<0||end<start||DataStart+end>d.Length)throw new InvalidDataException("SPR 프레임 범위가 올바르지 않습니다: "+path);
            var argb=new int[w*h];
            int p=DataStart+start,stop=DataStart+end,o=0;
            if(end-start==w*h) {
                for(;o<w*h;o++)argb[o]=palette[d[p+o]].ToArgb();
            } else {
                while(p<stop&&o<w*h) {
                    byte b=d[p];
                    if(b==0xFE&&p+1<stop) { o+=d[p+1]; p+=2; }
                    else { argb[o++]=palette[b].ToArgb(); p++; }
                }
            }
            var bmp=new Bitmap(w,h,PixelFormat.Format32bppArgb);
            var data=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
            try {
                for(int y=0;y<h;y++)Marshal.Copy(argb,y*w,new IntPtr(data.Scan0.ToInt64()+(long)y*data.Stride),w);
            } finally { bmp.UnlockBits(data); }
            return bmp;
        }
    }
}
