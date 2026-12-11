/* ESL launcher replay engine: records a battle and plays it back inside [ESL]Syw2plus.exe.
 *
 * How it works (addresses are for SHA-256 66a8d235...711e; see docs/REPLAY.md):
 *  - Every player command, local or from the network, goes through one queue
 *    (8 slots x 50 entries x 0x3C bytes at 0x8931E8). The consumer 0x4AE800 runs once per
 *    simulation tick and executes the entries that are due. A detour at 0x4AE8E1 sees each
 *    entry right before its "due" test; we store the due ones as (tick, slot, index, 60 bytes).
 *    (ESL's own core hooks 0x4AE8EF a few bytes later, so it still filters as usual.)
 *  - At the first battle frame we write the game's own save (0x440C20) to a private file and,
 *    in single player, load it straight back (0x440FF0) so the recorded game and the replay
 *    start from exactly the same loaded state.
 *  - Every HASH_EVERY ticks we hash the memory blocks the save writes, in chunks, so playback
 *    can tell where it diverges.
 *  - Playback starts from the main menu: we answer the menu with "load" (0x22), make the load
 *    dialog (0x493CA0) load our file instead, then each tick replace the queue with the
 *    recorded entries for that tick and drop local input.
 * The launcher turns recording on with ESL_REPLAY_RECORD=1 and starts playback with
 * ESL_REPLAY_PLAY=<file> or, while the game runs, with a request file plus a named event. */
#include <windows.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include "esl_hook.h"

/* game addresses */
#define TICK            0x008924B8u  /* simulation tick, dword */
#define QUEUE           0x008931E8u  /* command queue */
#define QUEUE_SLOT      0xBB8u
#define QUEUE_ENTRY     0x3Cu
#define QUEUE_BYTES     (8u*QUEUE_SLOT)
#define PENDING_FLAG    0x008931E4u  /* word: local command waiting */
#define NET_A           0x00B93960u
#define NET_B           0x00B93964u
#define NET_C           0x00B93968u
#define NET_LATENCY     0x006376CCu
#define LOAD_FLAG       0x00B93984u  /* word, cleared after an in-battle load */
#define POSTLOAD_OBJ    0x008925E0u
#define FN_CONSUMER     0x004AE800u
#define FN_BATTLE_FRAME 0x0041C770u
#define FN_TITLE_MENU   0x00494BC0u
#define FN_LOAD_DIALOG  0x00493CA0u
#define FN_SAVE_PATH    0x00440A80u
#define FN_SAVE         0x00440C20u
#define FN_LOAD         0x00440FF0u
#define FN_POSTLOAD     0x004C70D0u
#define SITE_CONSUMER   0x0041C86Cu
#define SITE_BATTLE     0x004245D2u
#define SITE_TITLE_MENU 0x004248C0u
#define SITE_LOAD_DLG   0x004A3001u
#define SITE_PATH_SAVE  0x00440C31u
#define SITE_PATH_LOAD  0x00441001u
#define SITE_MENU_LOAD  0x004D6B98u
#define DETOUR_EXEC     0x004AE8E1u  /* mov edx,[TICK] right before the "due" test; ESL hooks 0x4AE8EF */
#define DETOUR_BACK     0x004AE8E7u
#define TITLE_CODE_LOAD 0x22

#define SLOT_RECORD     7771
#define SLOT_PLAY       7772
#define HASH_EVERY      10
#define HASH_CHUNKS     64
#define START_TICK      1
#define MIN_TICKS       40
#define DESYNC_CHECKS   10   /* consecutive differing hash checks (100 ticks) that count as a desync */

#define TAG_START  1u
#define TAG_CMDS   2u
#define TAG_HASHES 3u
#define TAG_INFO   4u
#define TAG_END    0xFFFFFFFFu

#pragma pack(push,1)
typedef struct { DWORD tick; BYTE slot,index; WORD size; BYTE data[QUEUE_ENTRY]; } Cmd;
typedef struct { DWORD tick,count; DWORD h[HASH_CHUNKS]; } HashRec;
#pragma pack(pop)

typedef struct { BYTE *p; DWORD n,cap; } Buf;

typedef int  (*Fn0)(void);
typedef int  (*FnSlot)(int);
typedef int  (*FnPath)(int,char*);
typedef void (THISCALL *FnThis)(void*);

static struct {
    int enabled,active,reload;
    DWORD startTick,lastTick,lastHashTick,startMs;
    SYSTEMTIME started;
    char pathA[MAX_PATH]; WCHAR pathW[MAX_PATH];
    Buf start,cmds,hashes;
} rec;

static struct {
    int pending;           /* 1 = answer the menu with "load", 2 = waiting for the load dialog */
    int active,finished;
    BYTE *file; DWORD fileSize;
    const Cmd *cmds; DWORD ncmds,cur;
    const HashRec *hashes; DWORD nhashes,hcur;
    DWORD lastTick,lastCmdTick,checks,bad,firstBad,streak,diverged;
    DWORD chunkBad[HASH_CHUNKS];
    int bootOnly;          /* test: load the start state but do not inject (lets the run be recorded) */
    char pathA[MAX_PATH]; WCHAR pathW[MAX_PATH];
    HANDLE requestEvent;
} play;

static int installed;

/* ---------- small helpers ---------- */

static int bufAdd(Buf *b,const void *d,DWORD n) {
    if(b->n+n>b->cap) {
        DWORD c=b->cap?b->cap*2:65536; while(c<b->n+n)c*=2;
        BYTE *p=(BYTE*)realloc(b->p,c); if(!p)return 0;
        b->p=p; b->cap=c;
    }
    memcpy(b->p+b->n,d,n); b->n+=n; return 1;
}
static void bufFree(Buf *b) { free(b->p); b->p=NULL; b->n=b->cap=0; }

static int dataDir(WCHAR *out,const WCHAR *sub) {
    DWORD n=GetEnvironmentVariableW(L"LOCALAPPDATA",out,MAX_PATH);
    if(!n||n>MAX_PATH-60)return 0;
    wcscat(out,L"\\ESL"); CreateDirectoryW(out,NULL);
    if(sub) { wcscat(out,L"\\"); wcscat(out,sub); CreateDirectoryW(out,NULL); }
    return 1;
}

/* The game builds save paths in a 256-byte ANSI buffer: use the 8.3 form of our folder. */
static int ansiPath(const WCHAR *dir,const char *name,char *out) {
    WCHAR shortDir[MAX_PATH];
    DWORD n=GetShortPathNameW(dir,shortDir,MAX_PATH);
    if(!n||n>=MAX_PATH)wcscpy(shortDir,dir);
    char a[MAX_PATH]; BOOL lossy=FALSE;
    if(!WideCharToMultiByte(CP_ACP,0,shortDir,-1,a,sizeof a,NULL,&lossy)||lossy)return 0;
    if(strlen(a)+strlen(name)+2>200)return 0;
    sprintf(out,"%s\\%s",a,name);
    return 1;
}

static BYTE *readAll(const WCHAR *path,DWORD *size,DWORD limit) {
    HANDLE h=CreateFileW(path,GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE,NULL,OPEN_EXISTING,0,NULL);
    if(h==INVALID_HANDLE_VALUE)return NULL;
    DWORD hi=0,n=GetFileSize(h,&hi),got=0;
    BYTE *p=NULL;
    if(!hi&&n&&n<=limit&&(p=(BYTE*)malloc(n))) {
        if(!ReadFile(h,p,n,&got,NULL)||got!=n) { free(p); p=NULL; }
    }
    CloseHandle(h);
    if(p)*size=n;
    return p;
}

static int writeAll(HANDLE h,const void *d,DWORD n) { DWORD w; return WriteFile(h,d,n,&w,NULL)&&w==n; }

static int isNetGame(void) {
    return *(int*)NET_A==1||(*(int*)NET_B==1&&*(int*)NET_C==0);
}

/* ---------- state hash ---------- */

static const struct { DWORD addr,len,chunks; } hashRanges[]={
    {0x00892410u,0x000E397Cu,32},  /* world block (units, tick, queue...) */
    {0x00639350u,0x00030238u,8},
    {0x00B3DDA8u,0x0000597Eu,8},   /* nation tables */
    {0x00B437A8u,0x0000FD20u,8},
    {0x00B5B358u,0x00007E90u,8},
};
/* Memory that is not simulation state and legitimately differs between the live game and the replay:
 * command queue and local input, unit selection, camera, the minimap (drawn around the camera of
 * the local player, 0x4324E0) and wall-clock timers. Found by diffing recorded vs replayed memory. */
static const struct { DWORD lo,hi; } hashSkip[]={
    {0x008929A0u,0x008929C0u},  /* selection helper */
    {0x00892F00u,0x00899400u},  /* pending command, queue, selection list */
    {0x008DCA0Eu,0x008F45BEu},  /* minimap colours (180x180 words) + redraw flags (180x180) */
    {0x00974204u,0x00974214u},  /* camera jump request */
    {0x00975918u,0x00975924u},  /* timers */
    {0x00B42D7Cu,0x00B42D84u},  /* camera tile */
    {0x00B43724u,0x00B43726u},  /* camera moved flags */
};
static int skipped(DWORD a) {
    for(unsigned i=0;i<sizeof hashSkip/sizeof *hashSkip;i++)if(a>=hashSkip[i].lo&&a<hashSkip[i].hi)return 1;
    return 0;
}

static void hashState(DWORD *out) {
    int k=0;
    for(unsigned r=0;r<sizeof hashRanges/sizeof *hashRanges;r++) {
        DWORD step=hashRanges[r].len/hashRanges[r].chunks;
        for(DWORD c=0;c<hashRanges[r].chunks;c++,k++) {
            DWORD a=hashRanges[r].addr+c*step;
            DWORD e=c+1==hashRanges[r].chunks?hashRanges[r].addr+hashRanges[r].len:a+step;
            DWORD h=2166136261u;
            for(;a+4<=e;a+=4) {
                if(skipped(a))continue;
                h=(h^*(const DWORD*)a)*16777619u;
            }
            for(;a<e;a++)if(!skipped(a))h=(h^*(const BYTE*)a)*16777619u;
            out[k]=h;
        }
    }
}

static DWORD dumpTick,testStopTick;
/* diagnostics: ESL_REPLAY_DUMP=<tick> writes the hashed memory to tmp\\dump-*.bin */
static int testRecPlay;  /* test: record while a replay plays (re-records its commands through the record path) */
static void dumpState(const char *kind,DWORD tick) {
    WCHAR dir[MAX_PATH],f[MAX_PATH];
    if(!dataDir(dir,L"tmp"))return;
    swprintf(f,MAX_PATH,L"%ls\\dump-%hs-%lu.bin",dir,kind,tick);
    HANDLE h=CreateFileW(f,GENERIC_WRITE,0,NULL,CREATE_ALWAYS,0,NULL);
    if(h==INVALID_HANDLE_VALUE)return;
    for(unsigned r=0;r<sizeof hashRanges/sizeof *hashRanges;r++)writeAll(h,(void*)hashRanges[r].addr,hashRanges[r].len);
    CloseHandle(h); logLine("replay: dumped %s state at tick %lu",kind,tick);
}

/* ---------- recording ---------- */

static void recordFinish(const char *why) {
    if(!rec.active)return;
    rec.active=0;
    DWORD ticks=rec.lastTick>rec.startTick?rec.lastTick-rec.startTick:0;
    DWORD secs=(GetTickCount()-rec.startMs)/1000;
    if(ticks<MIN_TICKS) {
        logLine("replay: recording dropped (%s, %lu ticks)",why,ticks);
        goto done;
    }
    WCHAR dir[MAX_PATH],path[MAX_PATH],tmp[MAX_PATH];
    DWORD n=GetEnvironmentVariableW(L"ESL_REPLAY_DIR",dir,MAX_PATH);
    if(!n||n>=MAX_PATH-40) { if(!dataDir(dir,L"Replays"))goto done; }
    else CreateDirectoryW(dir,NULL);
    SYSTEMTIME *t=&rec.started;
    swprintf(path,MAX_PATH,L"%ls\\%04d%02d%02d-%02d%02d%02d.eslreplay",dir,t->wYear,t->wMonth,t->wDay,t->wHour,t->wMinute,t->wSecond);
    swprintf(tmp,MAX_PATH,L"%ls.partial",path);

    char ver[32]="",sha[80]="",meta[1024],info[256];
    GetEnvironmentVariableA("ESL_LAUNCHER_VERSION",ver,sizeof ver);
    GetEnvironmentVariableA("ESL_GAME_SHA256",sha,sizeof sha);
    for(char *c=ver;*c;c++)if(*c=='"'||*c=='\\')*c='_';
    for(char *c=sha;*c;c++)if(*c=='"'||*c=='\\')*c='_';
    int ml=sprintf(meta,"{\"FormatVersion\":1,\"LauncherVersion\":\"%s\",\"GameExeSha256\":\"%s\",\"Recorded\":\"%04d-%02d-%02dT%02d:%02d:%02d\",\"Map\":\"\",\"DurationSeconds\":%lu,\"Ticks\":%lu,\"Players\":[]}",
        ver,sha,t->wYear,t->wMonth,t->wDay,t->wHour,t->wMinute,t->wSecond,secs,ticks);
    int il=sprintf(info,"engine=1\nstartTick=%lu\nlastTick=%lu\nhashEvery=%d\nhashChunks=%d\nreload=%d\nnet=%d\nend=%s\n",
        rec.startTick,rec.lastTick,HASH_EVERY,HASH_CHUNKS,rec.reload,isNetGame(),why);

    HANDLE h=CreateFileW(tmp,GENERIC_WRITE,0,NULL,CREATE_ALWAYS,0,NULL);
    if(h==INVALID_HANDLE_VALUE) { logLine("replay: cannot create output (%lu)",GetLastError()); goto done; }
    DWORD tag,len; int ok=writeAll(h,"ESLRPL01",8);
    len=ml; ok=ok&&writeAll(h,&len,4)&&writeAll(h,meta,ml);
    struct { DWORD tag; const void *p; DWORD n; } sec[]={
        {TAG_START,rec.start.p,rec.start.n},{TAG_CMDS,rec.cmds.p,rec.cmds.n},
        {TAG_HASHES,rec.hashes.p,rec.hashes.n},{TAG_INFO,info,(DWORD)il}};
    for(unsigned i=0;i<4&&ok;i++) {
        tag=sec[i].tag; len=sec[i].n;
        ok=writeAll(h,&tag,4)&&writeAll(h,&len,4)&&(!len||writeAll(h,sec[i].p,len));
    }
    tag=TAG_END; ok=ok&&writeAll(h,&tag,4);
    CloseHandle(h);
    if(!ok||!MoveFileExW(tmp,path,MOVEFILE_REPLACE_EXISTING)) {
        logLine("replay: writing failed (%lu)",GetLastError()); DeleteFileW(tmp); goto done;
    }
    logLine("replay: saved %lu ticks, %lu commands (%s)",ticks,rec.cmds.n/(DWORD)sizeof(Cmd),why);
done:
    bufFree(&rec.start); bufFree(&rec.cmds); bufFree(&rec.hashes);
    DeleteFileW(rec.pathW);
}

/* Returns 1 when this frame must be skipped (the state was just reloaded). */
static int recordStart(void) {
    rec.enabled=0;  /* until the save works */
    if(!((FnSlot)FN_SAVE)(SLOT_RECORD)) { logLine("replay: start save failed"); return 0; }
    int net=isNetGame();
    if(!net) {
        /* load the save straight back: the recording then starts from a loaded state, just like playback */
        if(!((FnSlot)FN_LOAD)(SLOT_RECORD)) { logLine("replay: reload failed"); DeleteFileW(rec.pathW); return 0; }
        *(WORD*)LOAD_FLAG=0;
        ((FnThis)FN_POSTLOAD)((void*)POSTLOAD_OBJ);
    }
    DWORD n=0; BYTE *p=readAll(rec.pathW,&n,64u<<20);
    rec.enabled=1;
    if(!p) { logLine("replay: cannot read start save"); return !net; }
    rec.start.p=p; rec.start.n=rec.start.cap=n;
    rec.active=1; rec.reload=!net;
    rec.startTick=rec.lastTick=*(DWORD*)TICK; rec.lastHashTick=0xFFFFFFFFu;
    rec.startMs=GetTickCount(); GetLocalTime(&rec.started);
    logLine("replay: recording from tick %lu (%s, save %lu bytes)",rec.startTick,net?"network":"single",n);
    return !net;
}

/* Called by the detour for every queue entry; due = frame + latency. */
void __attribute__((used,cdecl)) eslOnExecEntry(const BYTE *entry,DWORD due) {
    if(!rec.active||due!=*(DWORD*)TICK)return;
    DWORD off=(DWORD)entry-QUEUE;
    if(off>=QUEUE_BYTES)return;
    Cmd c; c.tick=*(DWORD*)TICK; c.slot=(BYTE)(off/QUEUE_SLOT); c.index=(BYTE)(off%QUEUE_SLOT/QUEUE_ENTRY);
    c.size=QUEUE_ENTRY; memcpy(c.data,entry,QUEUE_ENTRY);
    bufAdd(&rec.cmds,&c,sizeof c);
}

DWORD eslExecBack=DETOUR_BACK;
__asm__(
    ".text\n"
    ".globl _eslExecStub\n"
    "_eslExecStub:\n"
    "  pushfl\n"
    "  pushal\n"
    "  pushl %ecx\n"
    "  pushl %ebp\n"
    "  call _eslOnExecEntry\n"
    "  addl $8,%esp\n"
    "  popal\n"
    "  popfl\n"
    "  movl 0x8924B8,%edx\n"
    "  jmp *_eslExecBack\n");
void eslExecStub(void);

/* ---------- playback ---------- */

static void logChunkStats(void) {
    char line[HASH_CHUNKS*16+1]; int len=0;
    for(int i=0;i<HASH_CHUNKS;i++)
        if(play.chunkBad[i])len+=sprintf(line+len,"%d:%lu ",i,play.chunkBad[i]);
    if(len)logLine("replay: differing chunks (chunk:count) %s",line);
}

static void playStop(const char *why) {
    if(play.active&&!play.finished)logChunkStats();
    if(play.active||play.pending)
        logLine("replay: playback %s (checks %lu, mismatches %lu%s%lu)",why,play.checks,play.bad,play.bad?", first at tick ":"",play.bad?play.firstBad:0);
    play.active=play.pending=0;
}

static int playOpen(const WCHAR *file) {
    playStop("replaced");
    free(play.file); play.file=NULL; play.fileSize=0;
    play.cmds=NULL; play.hashes=NULL; play.ncmds=play.nhashes=play.cur=play.hcur=0;
    DWORD size=0; BYTE *p=readAll(file,&size,256u<<20);
    if(!p) { logLine("replay: cannot read %ls",file); return 0; }
    const BYTE *start=NULL; DWORD startLen=0;
    if(size<16||memcmp(p,"ESLRPL01",8)) goto bad;
    DWORD pos=12+*(DWORD*)(p+8);
    if(pos>size) goto bad;
    for(;;) {
        if(pos+4>size) goto bad;
        DWORD tag=*(DWORD*)(p+pos); pos+=4;
        if(tag==TAG_END)break;
        if(pos+4>size) goto bad;
        DWORD len=*(DWORD*)(p+pos); pos+=4;
        if(len>size-pos) goto bad;
        if(tag==TAG_START) { start=p+pos; startLen=len; }
        else if(tag==TAG_CMDS) { play.cmds=(const Cmd*)(p+pos); play.ncmds=len/sizeof(Cmd); }
        else if(tag==TAG_HASHES) { play.hashes=(const HashRec*)(p+pos); play.nhashes=len/sizeof(HashRec); }
        pos+=len;
    }
    if(!start) goto bad;
    WCHAR dir[MAX_PATH];
    if(!dataDir(dir,L"tmp")||!ansiPath(dir,"play.dat",play.pathA)) { logLine("replay: no temp path"); free(p); return 0; }
    swprintf(play.pathW,MAX_PATH,L"%ls\\play.dat",dir);
    HANDLE h=CreateFileW(play.pathW,GENERIC_WRITE,0,NULL,CREATE_ALWAYS,0,NULL);
    int ok=h!=INVALID_HANDLE_VALUE&&writeAll(h,start,startLen);
    if(h!=INVALID_HANDLE_VALUE)CloseHandle(h);
    if(!ok) { logLine("replay: cannot write start state"); free(p); return 0; }
    play.file=p; play.fileSize=size;
    play.lastCmdTick=play.ncmds?play.cmds[play.ncmds-1].tick:0;
    if(play.nhashes&&play.hashes[play.nhashes-1].tick>play.lastCmdTick)play.lastCmdTick=play.hashes[play.nhashes-1].tick;
    play.pending=1;
    logLine("replay: opened %ls (%lu commands, %lu hashes)",file,play.ncmds,play.nhashes);
    return 1;
bad:
    logLine("replay: invalid file %ls",file);
    free(p); play.cmds=NULL; play.hashes=NULL; play.ncmds=play.nhashes=0;
    return 0;
}

/* The launcher writes the replay path (UTF-16) to play-request-<pid>.txt and sets the event. */
static void pollRequest(void) {
    if(!play.requestEvent||WaitForSingleObject(play.requestEvent,0)!=WAIT_OBJECT_0)return;
    WCHAR dir[MAX_PATH],req[MAX_PATH];
    if(!dataDir(dir,NULL))return;
    swprintf(req,MAX_PATH,L"%ls\\play-request-%lu.txt",dir,GetCurrentProcessId());
    DWORD n=0; BYTE *p=readAll(req,&n,8192);
    DeleteFileW(req);
    if(!p)return;
    WCHAR path[MAX_PATH]; DWORD chars=n/2, off=0;
    if(chars&&((WCHAR*)p)[0]==0xFEFF)off=1;
    if(chars-off>=MAX_PATH) { free(p); return; }
    memcpy(path,(WCHAR*)p+off,(chars-off)*2); path[chars-off]=0;
    free(p);
    for(WCHAR *c=path+wcslen(path);c>path&&(c[-1]=='\r'||c[-1]=='\n'||c[-1]==' ');)*--c=0;
    recordFinish("replay requested");
    playOpen(path);
}

static void playTick(DWORD tick) {
    *(WORD*)PENDING_FLAG=0;  /* no local input while watching */
    if(tick==play.lastTick)return;
    play.lastTick=tick;
    memset((void*)QUEUE,0,QUEUE_BYTES);
    DWORD lat=isNetGame()?*(DWORD*)NET_LATENCY:1;
    while(play.cur<play.ncmds&&play.cmds[play.cur].tick<tick)play.cur++;
    for(;play.cur<play.ncmds&&play.cmds[play.cur].tick==tick;play.cur++) {
        const Cmd *c=&play.cmds[play.cur];
        if(c->slot>=8||c->index>=QUEUE_SLOT/QUEUE_ENTRY)continue;
        BYTE *dst=(BYTE*)QUEUE+c->slot*QUEUE_SLOT+c->index*QUEUE_ENTRY;
        memcpy(dst,c->data,QUEUE_ENTRY);
        *(DWORD*)(dst+0x10)=tick-lat;  /* execute this tick */
    }
    if(dumpTick&&tick==dumpTick)dumpState("play",tick);
    while(play.hcur<play.nhashes&&play.hashes[play.hcur].tick<tick)play.hcur++;
    if(play.hcur<play.nhashes&&play.hashes[play.hcur].tick==tick) {
        DWORD h[HASH_CHUNKS]; hashState(h);
        const HashRec *r=&play.hashes[play.hcur];
        char diff[HASH_CHUNKS*3+1]; int nd=0,len=0;
        for(int i=0;i<HASH_CHUNKS&&i<(int)r->count;i++)
            if(h[i]!=r->h[i]) { nd++; len+=sprintf(diff+len,"%d,",i); play.chunkBad[i]++; }
        play.checks++;
        /* A few UI values differ for a moment (selection, camera); a real desync stays different. */
        if(nd) {
            if(!play.bad++)play.firstBad=tick;
            if(play.bad<=5)logLine("replay: tick %lu differs in %d chunks: %s",tick,nd,diff);
            if(++play.streak==DESYNC_CHECKS&&!play.diverged) {
                play.diverged=tick;
                logLine("replay: DESYNC - state differs for %d checks in a row since tick %lu (chunks %s)",DESYNC_CHECKS,tick-(DESYNC_CHECKS-1)*HASH_EVERY,diff);
            }
        } else play.streak=0;
    }
    if(!play.finished&&tick>play.lastCmdTick) {
        play.finished=1;
        logLine("replay: reached the end of the recording at tick %lu (checks %lu, mismatches %lu, %s)",tick,play.checks,play.bad,play.diverged?"DESYNC":"in sync");
        logChunkStats();
    }
}

/* ---------- hooks ---------- */

static int hookConsumer(void) {
    DWORD tick=*(DWORD*)TICK;
    if(play.active) playTick(tick);
    if(rec.active&&(!play.active||testRecPlay)) {
        if(tick<rec.lastTick) recordFinish("tick went back");
        else {
            rec.lastTick=tick;
            if(dumpTick&&tick==dumpTick)dumpState("rec",tick);
            if(testStopTick&&tick>=testStopTick) { recordFinish("test stop"); rec.enabled=0; return ((Fn0)FN_CONSUMER)(); }
            if(tick!=rec.lastHashTick&&(tick-rec.startTick)%HASH_EVERY==0) {
                HashRec r; r.tick=tick; r.count=HASH_CHUNKS; hashState(r.h);
                bufAdd(&rec.hashes,&r,sizeof r); rec.lastHashTick=tick;
            }
        }
    }
    return ((Fn0)FN_CONSUMER)();
}

static int hookBattleFrame(void) {
    if(rec.enabled&&!rec.active&&(!play.active||testRecPlay)&&*(DWORD*)TICK>=START_TICK) {
        if(recordStart())return 0;
    }
    return ((Fn0)FN_BATTLE_FRAME)();
}

static int hookTitleMenu(void) {
    if(!play.pending)pollRequest();
    if(play.pending==1) { play.pending=2; logLine("replay: opening the load screen"); return TITLE_CODE_LOAD; }
    static int testDone;
    if(!testDone) {  /* test hook: ESL_REPLAY_TEST_MENU=<title code> picks a menu entry once */
        char v[16]=""; testDone=1;
        if(GetEnvironmentVariableA("ESL_REPLAY_TEST_MENU",v,sizeof v)&&atoi(v)>0) { logLine("replay: test menu %s",v); return atoi(v); }
    }
    return ((Fn0)FN_TITLE_MENU)();
}

static int hookLoadDialog(void) {
    if(play.pending==2) {
        play.pending=0;
        if(play.bootOnly&&((FnSlot)FN_LOAD)(SLOT_PLAY)) { logLine("replay: test boot loaded"); return 3; }
        if(!play.bootOnly&&((FnSlot)FN_LOAD)(SLOT_PLAY)) {
            play.active=1; play.finished=0; play.cur=play.hcur=0; play.lastTick=0xFFFFFFFFu;
            play.checks=play.bad=play.firstBad=play.streak=play.diverged=0; memset(play.chunkBad,0,sizeof play.chunkBad);

            logLine("replay: playback started at tick %lu",*(DWORD*)TICK);
            return 3;
        }
        logLine("replay: loading the start state failed");
    }
    return ((Fn0)FN_LOAD_DIALOG)();
}

static int hookSavePath(int slot,char *buf) {
    if(slot==SLOT_RECORD&&rec.pathA[0]) { strcpy(buf,rec.pathA); return 1; }
    if(slot==SLOT_PLAY&&play.pathA[0]) { strcpy(buf,play.pathA); return 1; }
    return ((FnPath)FN_SAVE_PATH)(slot,buf);
}

static int hookMenuLoad(int slot) {
    int r=((FnSlot)FN_LOAD)(slot);
    if(r) { recordFinish("game loaded"); playStop("ended by a load"); }
    return r;
}

void replayOnTitle(void) {
    if(!installed)return;
    recordFinish("back to menu");
    if(play.active)playStop("ended at the main menu");
}

void replayShutdown(void) {
    if(!installed)return;
    recordFinish("game closed");
    playStop("ended by exit");
}

static int detourExec(void) {
    static const BYTE expect[6]={0x8B,0x15,0xB8,0x24,0x89,0x00};
    BYTE *p=(BYTE*)DETOUR_EXEC; DWORD old;
    if(memcmp(p,expect,6))return 0;
    if(!VirtualProtect(p,6,PAGE_EXECUTE_READWRITE,&old))return 0;
    p[0]=0xE9; *(LONG*)(p+1)=(LONG)((DWORD)eslExecStub-(DETOUR_EXEC+5)); p[5]=0x90;
    VirtualProtect(p,6,old,&old);
    FlushInstructionCache(GetCurrentProcess(),p,6);
    return 1;
}

void replayInstall(void) {
    struct { DWORD site,expect; void *hook; } s[]={
        {SITE_CONSUMER,  FN_CONSUMER,    (void*)hookConsumer},
        {SITE_BATTLE,    FN_BATTLE_FRAME,(void*)hookBattleFrame},
        {SITE_TITLE_MENU,FN_TITLE_MENU,  (void*)hookTitleMenu},
        {SITE_LOAD_DLG,  FN_LOAD_DIALOG, (void*)hookLoadDialog},
        {SITE_PATH_SAVE, FN_SAVE_PATH,   (void*)hookSavePath},
        {SITE_PATH_LOAD, FN_SAVE_PATH,   (void*)hookSavePath},
        {SITE_MENU_LOAD, FN_LOAD,        (void*)hookMenuLoad},
    };
    for(unsigned i=0;i<sizeof s/sizeof *s;i++) {
        DWORD t;
        if(!callTarget(s[i].site,&t)||t!=s[i].expect) { logLine("replay: unexpected code at %08lX; replay disabled",s[i].site); return; }
    }
    WCHAR dir[MAX_PATH];
    if(!dataDir(dir,L"tmp")) { logLine("replay: no data folder; replay disabled"); return; }
    char name[64]; sprintf(name,"rec-%lu.dat",GetCurrentProcessId());
    if(!ansiPath(dir,name,rec.pathA)) { logLine("replay: data path too long; replay disabled"); return; }
    swprintf(rec.pathW,MAX_PATH,L"%ls\\rec-%lu.dat",dir,GetCurrentProcessId());
    if(!detourExec()) { logLine("replay: unexpected code at %08lX; replay disabled",DETOUR_EXEC); return; }
    for(unsigned i=0;i<sizeof s/sizeof *s;i++)
        if(!patchCall(s[i].site,s[i].hook)) { logLine("replay: patch failed at %08lX",s[i].site); return; }
    sprintf(name,"Local\\ESL.Launcher.PlayReplay.%lu",GetCurrentProcessId());
    play.requestEvent=CreateEventA(NULL,FALSE,FALSE,name);
    installed=1;

    char flag[8]="";
    GetEnvironmentVariableA("ESL_REPLAY_RECORD",flag,sizeof flag);
    rec.enabled=flag[0]=='1';
    WCHAR file[MAX_PATH];
    DWORD n=GetEnvironmentVariableW(L"ESL_REPLAY_PLAY",file,MAX_PATH);
    if(n&&n<MAX_PATH)playOpen(file);
    else if((n=GetEnvironmentVariableW(L"ESL_REPLAY_BOOT",file,MAX_PATH))&&n<MAX_PATH) { play.bootOnly=playOpen(file); }
    flag[0]=0; GetEnvironmentVariableA("ESL_REPLAY_DUMP",flag,sizeof flag); dumpTick=strtoul(flag,NULL,10);
    flag[0]=0; GetEnvironmentVariableA("ESL_REPLAY_TEST_STOP",flag,sizeof flag); testStopTick=strtoul(flag,NULL,10);
    flag[0]=0; GetEnvironmentVariableA("ESL_REPLAY_TEST_RECPLAY",flag,sizeof flag); testRecPlay=flag[0]=='1';
    logLine("replay: installed (record %s)",rec.enabled?"on":"off");
}
