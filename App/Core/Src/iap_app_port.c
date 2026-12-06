/**
 * @file    iap_app_port.c
 * @brief   普通工程接入 STM32H743 IAP Bootloader 的唯一必需文件
 *
 * 用法：把本文件加入你的 Keil 工程，并把 IROM 起始地址改为 0x08020000、
 *       大小改为 0x1E0000。除此之外不需要改任何代码。
 *
 * 本文件承担两件事，均不依赖用户的 main.c 与 CubeMX 生成代码：
 *
 *   1. 在 0x08020400 放置 32 B 镜像头槽位，内容为 "KEIL" + 0xFF。
 *      Bootloader 以此识别"该镜像由调试器直烧"，只做向量表检查即放行。
 *      经串口 IAP 安装时，Bootloader 会先把这 32 B 清成 0xFF，再写入 IMAP 头。
 *
 *   2. 在 main() 之前把 SCB->VTOR 指向 0x08020000，替代在 Keil 里添加
 *      VECT_TAB_OFFSET / USER_VECT_TAB_ADDRESS 宏定义的做法。
 *      这样用调试器直接启动 App 时，中断向量表也指向正确位置。
 *
 * 协议常量若需调整，见 docs/PROTOCOL_REFERENCE.md；改动时须与 BL 及上位机同步。
 */
#include <stdint.h>

/* ---------------------------------------------------------------------------
 * 与 Bootloader 共用的布局常量（改动须与 BL/myCode/Boot/iap_image.h 一致）
 * ------------------------------------------------------------------------- */
#define IAP_APP_BASE        0x08020000U
#define IAP_HDR_OFFSET      0x400U
#define IAP_HDR_ADDR        (IAP_APP_BASE + IAP_HDR_OFFSET)
#define IAP_HDR_SIZE        32U

#define IAP_HDR_MAGIC_KEIL  0x4C49454BU     /* "KEIL"，小端写入即 4B 45 49 4C */

#define SCB_VTOR            (*(volatile uint32_t *)0xE000ED08U)

/* ---------------------------------------------------------------------------
 * 1. 镜像头槽位
 *
 * 必须用绝对地址段，让链接器把它固定在 0x08020400。
 * __attribute__((used)) 不可省略，否则未被引用的常量数组会被链接器丢弃，
 * 导致该地址变成 0xFF，Bootloader 便不认这张镜像。
 *
 * AC6（ARMCLANG）用 section(".ARM.__at_0x08020400")；
 * 若改用 AC5，应写成 __attribute__((at(0x08020400))).
 * ------------------------------------------------------------------------- */
__attribute__((used, section(".ARM.__at_0x08020400")))
const uint8_t iap_boot_hdr_reserved[IAP_HDR_SIZE] =
{
    0x4B, 0x45, 0x49, 0x4C,             /* "KEIL" */
    0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF
};

/* ---------------------------------------------------------------------------
 * 2. 向量表基址
 *
 * 用 constructor 在 C 库初始化阶段执行，早于 main()，
 * 因此 SystemClock_Config() 与任何外设初始化之前 VTOR 已就位。
 *
 * 前提：链接脚本里 .init_array 段被正常展开（Keil 默认工程已处理）。
 * ------------------------------------------------------------------------- */
__attribute__((constructor))
static void iap_port_set_vtor(void)
{
    SCB_VTOR = IAP_APP_BASE;
}
