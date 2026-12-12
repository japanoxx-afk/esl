/* Menu screens at 1024x600, and the Windows pointer.
 *
 * 1. The menu screens (main menu, scenario, random game, HQNET ...) are fixed 800x600 pictures. They
 *    are all shown by one routine, 0x492700, which copies the back buffer to the screen, so at
 *    1024x600 their right side stayed black. That copy now stretches the 800 px to the whole width.
 *    The mouse x is scaled back to 800 in those screens, so buttons react where they are seen.
 *    The user name box of the main menu centres itself by the screen width; it gets 800 instead.
 *    Battles have their own copy routine (0x41C370) and are not touched.
 * 2. The game draws its own pointer and hid the Windows one once, at the start. In a window the
 *    Windows pointer can come back after Alt+Tab, and nothing took it away again (the window class
 *    has no pointer of its own). WM_SETCURSOR over the game picture is now answered with "no
 *    pointer"; title bar and frame keep theirs. That message only comes when the mouse moves over
 *    the window, so a timer also looks: pointer visible over the picture of the active game means
 *    it is taken away, whatever brought it back. */
#include <ddraw.h>
#include <string.h>
#include "esl_hook.h"

#define SCREEN_W       0x00E5BF1Cu
#define SCREEN_H       0x00E5BF20u
#define MENU_W         800
#define PRIMARY        0x00E5D434u
#define BACK           0x00E5D438u
#define STATE          0x004ED818u   /* current screen (word) */
#define STATE_TITLE_INIT 8
#define STATE_TITLE    9
#define FN_TITLE_FREE  0x004950D0u   /* releases the main menu's pictures before leaving it */
#define FN_MENU_SHOW   0x00492700u   /* begins with a call that draws the game's pointer;
                                      * the ESL plugin hooks it, so its current target is kept */
#define SITE_MOVE      0x0042434Bu   /* WM_MOUSEMOVE: mov eax,[esp+1Ch]; push 1; mov ecx,eax */
#define SITE_DEFPROC   0x00424522u   /* call dword ptr [DefWindowProcA] */
#define SITE_USER_BOX  0x004C8553u   /* mov eax,[SCREEN_W] */
#define SITE_NAME_BOX  0x004C93DBu   /* same, name entry in that box */
#define IMP_DEFPROC    0x004E5208u

static void (*drawPointer)(void);
static BYTE stretched[256];          /* screens shown by the stretching copy so far */

static void showMenu(void) {
    drawPointer();
    IDirectDrawSurface *to=*(IDirectDrawSurface**)PRIMARY,*from=*(IDirectDrawSurface**)BACK;
    RECT src={0,0,MENU_W,*(int*)SCREEN_H},dst={0,0,*(int*)SCREEN_W,*(int*)SCREEN_H};
    WORD s=*(WORD*)STATE;
    if(s==0xAA||s==0xD2||s==0xE6) { to->lpVtbl->Blt(to,NULL,from,NULL,DDBLT_WAIT,NULL); return; }  /* message boxes, centred by screen width */
    if(s<sizeof stretched)stretched[s]=1;
    to->lpVtbl->Blt(to,&dst,from,&src,DDBLT_WAIT,NULL);
    /* The main menu was built before this DLL was loaded; build it again, as after a battle, so its
     * user name box gets the new position. */
    static int rebuilt;
    if(!rebuilt&&s==STATE_TITLE) { rebuilt=1; ((void(*)(void))FN_TITLE_FREE)(); *(WORD*)STATE=STATE_TITLE_INIT; }
}

static DWORD __cdecl moveParam(DWORD lParam) __asm__("_moveParam") __attribute__((used));
static DWORD __cdecl moveParam(DWORD lParam) {
    WORD s=*(WORD*)STATE;
    if(s>=sizeof stretched||!stretched[s])return lParam;
    return MAKELONG((short)LOWORD(lParam)*MENU_W / *(int*)SCREEN_W,HIWORD(lParam));
}
/* returns the (scaled) lParam in eax and ecx, like the replaced instructions */
void hookMove(void) __asm__("_hookMove");
__asm__(".text\n_hookMove:\n"
    "pushl 0x20(%esp)\n"
    "call _moveParam\n"
    "addl $4,%esp\n"
    "movl %eax,%ecx\n"
    "ret\n");

static HWND game;
static VOID CALLBACK pointerCheck(HWND none,UINT m,UINT_PTR id,DWORD t) {
    (void)none; (void)m; (void)id; (void)t;
    static int seen;
    CURSORINFO ci={sizeof ci};
    if(GetForegroundWindow()!=game||!GetCursorInfo(&ci)||!(ci.flags&CURSOR_SHOWING)||!ci.hCursor)return;
    if(WindowFromPoint(ci.ptScreenPos)!=game)return;
    if(SendMessageA(game,WM_NCHITTEST,0,MAKELPARAM(ci.ptScreenPos.x,ci.ptScreenPos.y))!=HTCLIENT)return;
    SetCursor(NULL);
    if(seen++<5)logLine("screen: Windows pointer was showing over the game; hidden");
}

static LRESULT CALLBACK defProc(HWND h,UINT m,WPARAM w,LPARAM l) {
    if(!game) { game=h; SetTimer(h,0xE51C,100,pointerCheck); }
    if(m==WM_SYSCHAR&&w==VK_RETURN)return 0;   /* Alt+Enter (esl_window.c): no warning sound */
    if(m==WM_SETCURSOR&&(HWND)w==h&&LOWORD(l)==HTCLIENT) { SetCursor(NULL); return TRUE; }
    if(m==WM_SETFOCUS)SetCursor(NULL);   /* back by Alt+Tab, before the mouse moves */
    return (*(WNDPROC*)IMP_DEFPROC)(h,m,w,l);
}

static int patch(DWORD at,const void *old,const void *neu,int n) {
    DWORD prot;
    if(IsBadReadPtr((void*)at,n)||memcmp((void*)at,old,n)) { logLine("screen: unexpected code at %08lX",at); return 0; }
    if(!VirtualProtect((void*)at,n,PAGE_EXECUTE_READWRITE,&prot))return 0;
    memcpy((void*)at,neu,n);
    VirtualProtect((void*)at,n,prot,&prot);
    FlushInstructionCache(GetCurrentProcess(),(void*)at,n);
    return 1;
}
static void branch(BYTE *c,BYTE op,DWORD at,const void *to) { DWORD d=(DWORD)to-(at+5); c[0]=op; memcpy(c+1,&d,4); }

void screenInstall(void) {
    BYTE c[8],old[5];
    branch(c,0xE8,SITE_DEFPROC,(void*)defProc); c[5]=0x90;
    if(patch(SITE_DEFPROC,"\xFF\x15\x08\x52\x4E\x00",c,6))logLine("screen: Windows pointer hidden over the game");

    if(*(int*)SCREEN_W<=MENU_W)return;
    DWORD t;
    if(!callTarget(FN_MENU_SHOW,&t)) { logLine("screen: unexpected code at %08X; menus not stretched",FN_MENU_SHOW); return; }
    drawPointer=(void(*)(void))t;
    branch(c,0xE8,SITE_MOVE,(void*)hookMove); memcpy(c+5,"\x6A\x01\x90",3);
    if(!patch(SITE_MOVE,"\x8B\x44\x24\x1C\x6A\x01\x8B\xC8",c,8))return;
    BYTE w[5]={0xB8,MENU_W&255,MENU_W>>8,0,0};
    patch(SITE_USER_BOX,"\xA1\x1C\xBF\xE5\x00",w,5); patch(SITE_NAME_BOX,"\xA1\x1C\xBF\xE5\x00",w,5);
    memcpy(old,(void*)FN_MENU_SHOW,5); branch(c,0xE9,FN_MENU_SHOW,(void*)showMenu);
    if(patch(FN_MENU_SHOW,old,c,5))logLine("screen: menus stretched to %d px",*(int*)SCREEN_W);
}
