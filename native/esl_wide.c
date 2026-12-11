/* Wide screen (1024x600) support for [ESL]Syw2plus.exe.
 *
 * The launcher switches the display mode to 1024x600 before the game starts (src/WideScreen.cs).
 * The game then lays out its UI from the screen size, but the battle terrain is cached in a fixed
 * 832x512 buffer (0xBA3D30, 13x16 blocks of 64x32 px, dirty flags at 0x105796C with 16 bytes a row)
 * and the battle view is clipped to 0..0x33F x 0..0x1FF. With only that the right 192 px stay black.
 *
 * Here, once the main menu is up (before any battle), the terrain buffer is moved to a 1024x512
 * block, the clip right edge becomes 0x3FF and the dirty-block loops cover 16 columns. The cache's
 * incremental scroll (memmove of the buffer by one tile, hard-coded for 832) is skipped: when the
 * camera moves a tile, the whole view is marked dirty and redrawn instead. All of this only changes
 * drawing; the game state is untouched (replays stay in sync).
 *
 * Every site is checked against the expected bytes first; on any mismatch nothing is changed. */
#include <stdio.h>
#include <string.h>
#include "esl_hook.h"

#define SCREEN_W      0x00E5BF1Cu
#define SCREEN_H      0x00E5BF20u
#define VIEW_RIGHT    0x00B3AC88u   /* battle view clip, right edge */
#define GAME_STATE    0x004ED818u
#define BACK_SURFACE  0x0104FB2Cu
#define OLD_BUFFER    0x00BA3D30u
#define WIDE_W        1024
#define BUF_H         512

int wideOn;

typedef struct { DWORD at; BYTE len; BYTE old[5]; BYTE neu[5]; } Patch;

static void put32(BYTE *p,DWORD v) { memcpy(p,&v,4); }

static int writeCode(DWORD at,const BYTE *b,int n) {
    DWORD old;
    if(!VirtualProtect((void*)at,n,PAGE_EXECUTE_READWRITE,&old))return 0;
    memcpy((void*)at,b,n);
    VirtualProtect((void*)at,n,old,&old);
    FlushInstructionCache(GetCurrentProcess(),(void*)at,n);
    return 1;
}

void wideInstall(void) {
    if(*(DWORD*)SCREEN_W!=WIDE_W)return;
    BYTE *buf=(BYTE*)VirtualAlloc(NULL,WIDE_W*BUF_H+0x1000,MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE);
    if(!buf) { logLine("wide: no memory for the terrain buffer"); return; }
    Patch p[32]; int n=0;
#define IMM(a,o,v) do{ p[n].at=(a); p[n].len=4; put32(p[n].old,(o)); put32(p[n].neu,(v)); n++; }while(0)
    IMM(0x0041BF40u,OLD_BUFFER,(DWORD)buf);  IMM(0x0041BF4Au,0x340,WIDE_W);      /* terrain -> back buffer */
    IMM(0x00432917u,0x340,WIDE_W);           IMM(0x0043291Cu,OLD_BUFFER,(DWORD)buf); /* draw target for tiles */
    static const DWORD clip[]={0x0041B516u,0x00432491u,0x0043295Au,0x00433007u,0x0041B533u,0x0043249Du};
    for(unsigned i=0;i<sizeof clip/sizeof *clip;i++) IMM(clip[i],0x33F,WIDE_W-1);
    static const DWORD cols[]={0x0043299Bu,0x00432F9Cu,0x00432FBAu};   /* mov ecx,0xD: blocks per row */
    for(unsigned i=0;i<sizeof cols/sizeof *cols;i++) IMM(cols[i],0x0D,0x10);
#undef IMM
    /* 0x432A09: lea ebx,[ecx+1]; cmp eax,ebx  ->  jmp 0x432F82 (same tile: keep; else redraw all) */
    p[n].at=0x00432A09u; p[n].len=5; memcpy(p[n].old,"\x8D\x59\x01\x3B\xC3",5);
    p[n].neu[0]=0xE9; put32(p[n].neu+1,0x00432F82u-(0x00432A09u+5)); n++;

    for(int i=0;i<n;i++)
        if(IsBadReadPtr((void*)p[i].at,p[i].len)||memcmp((void*)p[i].at,p[i].old,p[i].len)) {
            logLine("wide: unexpected code at %08lX; terrain stays 832 px wide",p[i].at);
            VirtualFree(buf,0,MEM_RELEASE); return;
        }
    for(int i=0;i<n;i++)
        if(!writeCode(p[i].at,p[i].neu,p[i].len)) { logLine("wide: patch failed at %08lX",p[i].at); return; }
    *(DWORD*)VIEW_RIGHT=WIDE_W-1;   /* set once at startup (0x41B52D), long before we are injected */
    wideOn=1;
    logLine("wide: %lux%lu, terrain buffer moved (%d sites)",*(DWORD*)SCREEN_W,*(DWORD*)SCREEN_H,n);
}

typedef HRESULT (WINAPI *SurfGetDC)(void*,HDC*);
typedef HRESULT (WINAPI *SurfReleaseDC)(void*,HDC);

/* Right of the 800 px command panel the game leaves 826..1023 x 437..599 black: tile the panel's
 * stone edge (x 796..823, y 512..599) over it. Called just before the battle frame is presented. */
void wideFill(void) {
    if(!wideOn||*(WORD*)GAME_STATE!=3)return;
    void *surf=*(void**)BACK_SURFACE; if(!surf)return;
    void **vt=*(void***)surf; HDC dc=NULL;
    if(((SurfGetDC)vt[0x44/4])(surf,&dc)!=0||!dc)return;
    const int sx=796,sy=512,sw=28,sh=88,top=437,bottom=*(DWORD*)SCREEN_H;
    /* every other tile mirrored, so the copies join without hard seams */
    int row=0;
    for(int y=top;y<(int)bottom;y+=sh,row++) {
        int h=(int)bottom-y<sh?(int)bottom-y:sh, col=0;
        for(int x=826;x<WIDE_W;x+=sw,col++) {
            int fx=col&1, fy=row&1;
            StretchBlt(dc,fx?x+sw-1:x,fy?y+h-1:y,fx?-sw:sw,fy?-h:h,dc,sx,fy?sy+sh-h:sy,sw,h,SRCCOPY);
        }
    }
    ((SurfReleaseDC)vt[0x68/4])(surf,dc);
}
