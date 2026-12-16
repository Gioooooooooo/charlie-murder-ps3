/*
 * xbox_pad.c - Xbox 360/One USB controller → PS3 virtual pad
 *
 * Uses PSL1GHT's USB LDD framework to claim Xbox controllers by VID/PID, reads
 * interrupt-IN reports on a polling thread, maps buttons/sticks/triggers to the
 * DualShock 3 layout, and feeds padData into ioPadLddDataInsert so the system
 * treats it as a real controller everywhere (XMB, games, etc.).
 *
 * Xbox 360 wired:  VID 0x045E  PID 0x028E   20-byte input report
 * Xbox One:        VID 0x045E  PID 0x02D1    (and later revisions)
 *
 * Button mapping (Xbox → PS3):
 *   A → Cross       B → Circle      X → Square      Y → Triangle
 *   LB → L1         RB → R1         LT → L2         RT → R2
 *   Back → Select   Start → Start   Guide → PS
 *   LS → L3         RS → R3         D-pad → D-pad
 */

#ifdef __PPU__

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include <ppu-types.h>
#include <usb/usb.h>
#include <io/pad.h>
#include <sysmodule/sysmodule.h>

#include "xbox_pad.h"
#include "platform/cil_platform.h"
#include <stdarg.h>

#define MAX_XBOX_PADS  4

#define XBOX360_VID    0x045E
#define XBOX360_PID    0x028E

#define XBONE_VID      0x045E
#define XBONE_PID_V1   0x02D1
#define XBONE_PID_V2   0x02DD
#define XBONE_PID_V3   0x02E3
#define XBONE_PID_V4   0x0B00
#define XBONE_PID_V5   0x0B12

/* Xbox 360 input report button bits (wButtons, little-endian in report) */
#define X360_DPAD_UP     0x0001
#define X360_DPAD_DOWN   0x0002
#define X360_DPAD_LEFT   0x0004
#define X360_DPAD_RIGHT  0x0008
#define X360_START       0x0010
#define X360_BACK        0x0020
#define X360_LS          0x0040
#define X360_RS          0x0080
#define X360_LB          0x0100
#define X360_RB          0x0200
#define X360_GUIDE       0x0400
#define X360_A           0x1000
#define X360_B           0x2000
#define X360_X           0x4000
#define X360_Y           0x8000

typedef struct {
    int      active;
    int      dev_id;
    int      pipe_in;
    int      pipe_out;
    s32      pad_handle;    /* ioPadLddRegisterController handle */
    int      is_xbone;
    u8      *buf;           /* USB-allocated read buffer */
    volatile int reading;
    volatile int detached;
} xbox_dev;

static xbox_dev g_devs[MAX_XBOX_PADS];
static int g_usb_inited;
static int g_usb_module_loaded;   /* by us, so ours to unload */

/* stdout and the run log (cm_log.txt): on a retail console only the log can be read */
static void pad_log(const char *fmt, ...)
{
    char line[160];
    va_list ap;
    va_start(ap, fmt);
    int n = vsnprintf(line, sizeof(line), fmt, ap);
    va_end(ap);
    if (n < 0) return;
    if (n >= (int)sizeof(line)) n = (int)sizeof(line) - 1;
    cil_platform_write(1, line, (size_t)n);
    cil_platform_flush();
}
static int g_count;

/* find a free slot */
static xbox_dev *slot_alloc(void)
{
    for (int i = 0; i < MAX_XBOX_PADS; i++)
        if (!g_devs[i].active) return &g_devs[i];
    return NULL;
}

static xbox_dev *slot_by_dev(int dev_id)
{
    for (int i = 0; i < MAX_XBOX_PADS; i++)
        if (g_devs[i].active && g_devs[i].dev_id == dev_id)
            return &g_devs[i];
    return NULL;
}

/* convert signed 16-bit stick axis to 0-255 range (DS3 analog format) */
static u16 axis_to_u8(s16 v)
{
    int a = ((int)v + 32768) >> 8;
    if (a < 0) a = 0;
    if (a > 255) a = 255;
    return (u16)a;
}

/* build a padData from an Xbox 360 20-byte input report */
static void x360_report_to_pad(const u8 *report, padData *pd)
{
    memset(pd, 0, sizeof(*pd));
    pd->len = 24;  /* standard DS3 report length in 16-bit units */

    u16 btns = (u16)report[2] | ((u16)report[3] << 8);
    u8 lt_val = report[4];
    u8 rt_val = report[5];
    s16 lx = (s16)((u16)report[6]  | ((u16)report[7]  << 8));
    s16 ly = (s16)((u16)report[8]  | ((u16)report[9]  << 8));
    s16 rx = (s16)((u16)report[10] | ((u16)report[11] << 8));
    s16 ry = (s16)((u16)report[12] | ((u16)report[13] << 8));

    /* digital buttons */
    if (btns & X360_DPAD_UP)    pd->BTN_UP = 1;
    if (btns & X360_DPAD_DOWN)  pd->BTN_DOWN = 1;
    if (btns & X360_DPAD_LEFT)  pd->BTN_LEFT = 1;
    if (btns & X360_DPAD_RIGHT) pd->BTN_RIGHT = 1;
    if (btns & X360_START)      pd->BTN_START = 1;
    if (btns & X360_BACK)       pd->BTN_SELECT = 1;
    if (btns & X360_LS)         pd->BTN_L3 = 1;
    if (btns & X360_RS)         pd->BTN_R3 = 1;
    if (btns & X360_LB)         pd->BTN_L1 = 1;
    if (btns & X360_RB)         pd->BTN_R1 = 1;
    if (btns & X360_A)          pd->BTN_CROSS = 1;
    if (btns & X360_B)          pd->BTN_CIRCLE = 1;
    if (btns & X360_X)          pd->BTN_SQUARE = 1;
    if (btns & X360_Y)          pd->BTN_TRIANGLE = 1;

    /* triggers as digital buttons (threshold at 128) */
    if (lt_val > 128) pd->BTN_L2 = 1;
    if (rt_val > 128) pd->BTN_R2 = 1;

    /* analog sticks: DS3 uses 0-255 range, center at 128 */
    /* Xbox: Y axis is inverted relative to DS3 */
    pd->ANA_L_H = axis_to_u8(lx);
    pd->ANA_L_V = axis_to_u8((s16)(-(int)ly - 1));  /* invert Y */
    pd->ANA_R_H = axis_to_u8(rx);
    pd->ANA_R_V = axis_to_u8((s16)(-(int)ry - 1));

    /* pressure-sensitive values (DS3 supports 0-255, we give full or zero) */
    pd->PRE_CROSS    = pd->BTN_CROSS    ? 255 : 0;
    pd->PRE_CIRCLE   = pd->BTN_CIRCLE   ? 255 : 0;
    pd->PRE_SQUARE   = pd->BTN_SQUARE   ? 255 : 0;
    pd->PRE_TRIANGLE = pd->BTN_TRIANGLE ? 255 : 0;
    pd->PRE_L1       = pd->BTN_L1       ? 255 : 0;
    pd->PRE_R1       = pd->BTN_R1       ? 255 : 0;
    pd->PRE_L2       = lt_val;
    pd->PRE_R2       = rt_val;
    pd->PRE_UP       = pd->BTN_UP       ? 255 : 0;
    pd->PRE_DOWN     = pd->BTN_DOWN     ? 255 : 0;
    pd->PRE_LEFT     = pd->BTN_LEFT     ? 255 : 0;
    pd->PRE_RIGHT    = pd->BTN_RIGHT    ? 255 : 0;
}

/* USB read callback */
static void read_cb(s32 result, s32 count, void *arg)
{
    xbox_dev *d = (xbox_dev *)arg;
    if (result != USB_HC_CC_NOERR || d->detached) {
        d->reading = 0;
        return;
    }

    if (d->pad_handle >= 0 && count >= 14) {
        padData pd;
        if (!d->is_xbone) {
            x360_report_to_pad(d->buf, &pd);
        } else {
            /* Xbox One uses a different report format, but the button/axis
               positions are similar enough for basic support.  The report
               starts at byte 4 for buttons, 6 for triggers (u16 each),
               10 for sticks (s16 each).  Full GIP protocol handling is
               TODO — this covers the basic input report (ID 0x20). */
            if (d->buf[0] == 0x20 && count >= 18) {
                u8 fake360[20];
                memset(fake360, 0, sizeof(fake360));
                /* map Xbox One buttons (bytes 4-5) to 360 layout */
                u16 ob = (u16)d->buf[4] | ((u16)d->buf[5] << 8);
                u16 fb = 0;
                if (ob & 0x0001) fb |= X360_GUIDE;   /* sync/nexus */
                if (ob & 0x0004) fb |= X360_START;    /* menu */
                if (ob & 0x0008) fb |= X360_BACK;     /* view */
                if (ob & 0x0100) fb |= X360_DPAD_UP;
                if (ob & 0x0200) fb |= X360_DPAD_DOWN;
                if (ob & 0x0400) fb |= X360_DPAD_LEFT;
                if (ob & 0x0800) fb |= X360_DPAD_RIGHT;
                if (ob & 0x1000) fb |= X360_A;
                if (ob & 0x2000) fb |= X360_B;
                if (ob & 0x4000) fb |= X360_X;
                if (ob & 0x8000) fb |= X360_Y;
                if (ob & 0x0010) fb |= X360_LB;
                if (ob & 0x0020) fb |= X360_RB;
                if (ob & 0x0040) fb |= X360_LS;
                if (ob & 0x0080) fb |= X360_RS;
                fake360[2] = fb & 0xFF;
                fake360[3] = (fb >> 8) & 0xFF;
                /* triggers: Xbox One uses u16 LE at bytes 6,8 */
                u16 lt16 = (u16)d->buf[6] | ((u16)d->buf[7] << 8);
                u16 rt16 = (u16)d->buf[8] | ((u16)d->buf[9] << 8);
                fake360[4] = (u8)(lt16 >> 2);  /* 10-bit to 8-bit */
                fake360[5] = (u8)(rt16 >> 2);
                /* sticks: s16 LE at bytes 10,12,14,16 */
                memcpy(&fake360[6], &d->buf[10], 8);
                x360_report_to_pad(fake360, &pd);
            } else {
                d->reading = 0;
                return;
            }
        }
        ioPadLddDataInsert(d->pad_handle, &pd);
    }

    /* re-arm the read */
    if (!d->detached) {
        d->reading = 1;
        usbInterruptTransfer(d->pipe_in, d->buf, 64, read_cb, d);
    } else {
        d->reading = 0;
    }
}

/* USB LDD probe: accept Xbox 360 and Xbox One controllers */
static s32 xbox_probe(s32 dev_id)
{
    usbDeviceDescriptor *ddesc = usbScanStaticDescriptor(dev_id, NULL, USB_DESCRIPTOR_TYPE_DEVICE);
    if (!ddesc) return USB_PROBE_FAILED;

    u16 vid = ddesc->idVendor;
    u16 pid = ddesc->idProduct;

    if (vid == XBOX360_VID && pid == XBOX360_PID)   return USB_PROBE_SUCCEEDED;
    if (vid == XBONE_VID && (pid == XBONE_PID_V1 || pid == XBONE_PID_V2 ||
        pid == XBONE_PID_V3 || pid == XBONE_PID_V4 || pid == XBONE_PID_V5))
        return USB_PROBE_SUCCEEDED;

    return USB_PROBE_FAILED;
}

/* USB LDD attach: open pipes, register virtual pad, start reading */
static s32 xbox_attach(s32 dev_id)
{
    xbox_dev *d = slot_alloc();
    if (!d) return USB_ATTACH_FAILED;

    usbDeviceDescriptor *ddesc = usbScanStaticDescriptor(dev_id, NULL, USB_DESCRIPTOR_TYPE_DEVICE);
    if (!ddesc) return USB_ATTACH_FAILED;

    d->is_xbone = (ddesc->idProduct != XBOX360_PID);

    usbConfigDescriptor *cdesc = usbScanStaticDescriptor(dev_id, NULL, USB_DESCRIPTOR_TYPE_CONFIG);
    if (!cdesc) return USB_ATTACH_FAILED;

    usbInterfaceDescriptor *idesc = usbScanStaticDescriptor(dev_id, cdesc, USB_DESCRIPTOR_TYPE_INTERFACE);
    if (!idesc) return USB_ATTACH_FAILED;

    /* find interrupt IN endpoint */
    usbEndpointDescriptor *ep = NULL;
    void *ptr = idesc;
    while ((ptr = usbScanStaticDescriptor(dev_id, ptr, USB_DESCRIPTOR_TYPE_ENDPOINT)) != NULL) {
        usbEndpointDescriptor *e = (usbEndpointDescriptor *)ptr;
        if ((e->bmAttributes & USB_ENDPOINT_TRANSFER_TYPE_BITS) == USB_ENDPOINT_TRANSFER_TYPE_INTERRUPT &&
            (e->bEndpointAddress & USB_ENDPOINT_DIRECTION_BITS) == USB_ENDPOINT_DIRECTION_IN) {
            ep = e;
            break;
        }
    }
    if (!ep) return USB_ATTACH_FAILED;

    d->pipe_in = usbOpenPipe(dev_id, ep);
    if (d->pipe_in < 0) return USB_ATTACH_FAILED;

    /* allocate USB-DMA buffer */
    if (usbAllocateMemory((void **)&d->buf, 64) != 0) {
        usbClosePipe(d->pipe_in);
        return USB_ATTACH_FAILED;
    }

    /* register virtual pad — this makes the system see a new controller */
    d->pad_handle = ioPadLddRegisterController();
    if (d->pad_handle < 0) {
        pad_log("xbox_pad: ioPadLddRegisterController failed (%d)\n", d->pad_handle);
        usbFreeMemory(d->buf);
        usbClosePipe(d->pipe_in);
        return USB_ATTACH_FAILED;
    }

    d->dev_id = dev_id;
    d->active = 1;
    d->detached = 0;
    g_count++;

    s32 port = ioPadLddGetPortNo(d->pad_handle);
    pad_log("xbox_pad: attached %s controller (dev %d) as pad port %d\n",
           d->is_xbone ? "Xbox One" : "Xbox 360", dev_id, port);

    /* start reading input reports */
    d->reading = 1;
    usbInterruptTransfer(d->pipe_in, d->buf, 64, read_cb, d);

    return USB_ATTACH_SUCCEEDED;
}

/* USB LDD detach */
static s32 xbox_detach(s32 dev_id)
{
    xbox_dev *d = slot_by_dev(dev_id);
    if (!d) return USB_DETACH_FAILED;

    pad_log("xbox_pad: detached dev %d\n", dev_id);
    d->detached = 1;

    if (d->pad_handle >= 0) {
        ioPadLddUnregisterController(d->pad_handle);
        d->pad_handle = -1;
    }
    if (d->pipe_in >= 0) {
        usbClosePipe(d->pipe_in);
        d->pipe_in = -1;
    }
    if (d->buf) {
        usbFreeMemory(d->buf);
        d->buf = NULL;
    }

    d->active = 0;
    g_count--;
    return USB_DETACH_SUCCEEDED;
}

static usbLddOps g_xbox360_ops = {
    .name   = "xbox360_pad",
    .probe  = xbox_probe,
    .attach = xbox_attach,
    .detach = xbox_detach,
};

int xbox_pad_init(void)
{
    memset(g_devs, 0, sizeof(g_devs));
    for (int i = 0; i < MAX_XBOX_PADS; i++) {
        g_devs[i].pad_handle = -1;
        g_devs[i].pipe_in = -1;
    }
    g_count = 0;

    /* Without this module a console has no libusbd and usbInit jumps to an unset address.
       RPCS3 always has it, so the missing call does not show there. */
    s32 ret = sysModuleLoad(SYSMODULE_USB);
    if (ret == SYSMODULE_OK)
        g_usb_module_loaded = 1;
    else if (ret != (s32)SYSMODULE_ERR_DUPLICATE) {
        pad_log("xbox_pad: loading the USB module failed (0x%08x)\n", (unsigned)ret);
        return -1;
    }

    ret = usbInit();
    if (ret != 0 && ret != (s32)USB_ERR_ALREADY_INITIALIZED) {
        pad_log("xbox_pad: usbInit failed (0x%08x)\n", ret);
        return -1;
    }
    g_usb_inited = 1;

    /* register for Xbox 360 wired controller */
    ret = usbRegisterExtraLdd(&g_xbox360_ops, XBOX360_VID, XBOX360_PID);
    if (ret != 0)
        pad_log("xbox_pad: register Xbox 360 failed (0x%08x)\n", ret);

    /* register for Xbox One controller variants */
    usbRegisterExtraLdd(&g_xbox360_ops, XBONE_VID, XBONE_PID_V1);
    usbRegisterExtraLdd(&g_xbox360_ops, XBONE_VID, XBONE_PID_V2);
    usbRegisterExtraLdd(&g_xbox360_ops, XBONE_VID, XBONE_PID_V3);
    usbRegisterExtraLdd(&g_xbox360_ops, XBONE_VID, XBONE_PID_V4);
    usbRegisterExtraLdd(&g_xbox360_ops, XBONE_VID, XBONE_PID_V5);

    pad_log("xbox_pad: driver initialized, waiting for controllers\n");
    return 0;
}

void xbox_pad_shutdown(void)
{
    for (int i = 0; i < MAX_XBOX_PADS; i++) {
        if (g_devs[i].active)
            xbox_detach(g_devs[i].dev_id);
    }

    usbUnregisterExtraLdd(&g_xbox360_ops);

    if (g_usb_inited) {
        usbEnd();
        g_usb_inited = 0;
    }
    if (g_usb_module_loaded) {
        sysModuleUnload(SYSMODULE_USB);
        g_usb_module_loaded = 0;
    }
}

int xbox_pad_count(void)
{
    return g_count;
}

#endif /* __PPU__ */
