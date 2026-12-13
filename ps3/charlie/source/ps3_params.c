/* Process parameters of the game: priority 1001, 1 MB main-thread stack (the largest lv2
   allows for the primary thread; compiled C# with setjmp-based exception frames needs room). */
#include <sys/process.h>

SYS_PROCESS_PARAM(1001, 0x100000);
