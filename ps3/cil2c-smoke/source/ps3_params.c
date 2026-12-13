/* Process parameters for the cil2c smoke test: priority 1001, 1 MB main-thread stack
   (the default is small; managed code recursion and setjmp frames need room). */
#include <sys/process.h>

SYS_PROCESS_PARAM(1001, 0x100000);
