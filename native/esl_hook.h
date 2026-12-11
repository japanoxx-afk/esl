/* Shared helpers for the ESL launcher hook DLL. */
#ifndef ESL_HOOK_H
#define ESL_HOOK_H
#include <windows.h>

#define THISCALL __attribute__((thiscall))

void logLine(const char *fmt,...);
int  callTarget(DWORD site,DWORD *target);
int  patchCall(DWORD site,void *hook);

void replayInstall(void);   /* after the menu hooks are in place */
void replayOnTitle(void);   /* every time the main menu is (re)built */
void replayShutdown(void);  /* DLL_PROCESS_DETACH */

void wideInstall(void);     /* 1024x600: widen the terrain cache (esl_wide.c) */
void wideFill(void);        /* before a battle frame is presented */
#endif
