/**
 * @file    iap_app_port.c
 * @brief   普通工程接入 STM32H743 IAP Bootloader 的唯一源文件
 *
 * 用法：把本文件与 iap_app_port.h 加入 Keil 工程；
 *       在串口收包路径调用一次 AppBootCmd_Feed(rx_buf, rx_len);
 *       把 IROM 起始地址改为 0x08020000、大小改为 0x1E0000。
 * 除此之外不需要修改 main.c 或任何 CubeMX 生成代码。
 *
 * 本文件承担三件事：
 *
 *   1. 在 0x08020400 放置 32 B 镜像头槽位，内容为 "KEIL" + 0xFF。
 *      Bootloader 以此识别"该镜像由调试器直烧"，只做向量表检查即放行。
 *      经串口 IAP 安装时，Bootloader 会先把这 32 B 清成 0xFF，再写入 IMAP 头。
 *
 *   2. 在 main() 之前把 SCB->VTOR 指向 0x08020000，替代在 Keil 里添加
 *      VECT_TAB_OFFSET / USER_VECT_TAB_ADDRESS 宏定义的做法。
 *      这样用调试器直接启动 App 时，中断向量表也指向正确位置。
 *
 *   3. 监听 CMD_ENTER_BOOT(0x40)：写请求标志到固定 RAM 地址后软复位，
 *      Bootloader 启动时读取该标志，命中则驻留升级模式。
 *
 * 协议常量若需调整，见 docs/PROTOCOL_REFERENCE.md；改动时须与 BL 及上位机同步。
 */
#include "iap_app_port.h"
#include "main.h"

/* ---------------------------------------------------------------------------
 * 与 Bootloader 共用的布局常量（改动须与 BL/myCode/Boot/iap_image.h 一致）
 * ------------------------------------------------------------------------- */
#define IAP_APP_BASE        0x08020000U
#define IAP_HDR_OFFSET      0x400U
#define IAP_HDR_ADDR        (IAP_APP_BASE + IAP_HDR_OFFSET)
#define IAP_HDR_SIZE        32U

#define IAP_HDR_MAGIC_KEIL  0x4C49454BU     /* "KEIL"，小端写入即 4B 45 49 4C */

#define SCB_VTOR            (*(volatile uint32_t *)0xE000ED08U)

/* ===========================================================================
 * 1. 镜像头槽位
 *
 * 必须用绝对地址段，让链接器把它固定在 0x08020400。
 * __attribute__((used)) 不可省略，否则未被引用的常量数组会被链接器丢弃，
 * 导致该地址变成 0xFF，Bootloader 便不认这张镜像。
 *
 * AC6（ARMCLANG）用 section(".ARM.__at_0x08020400")；
 * 若改用 AC5，应写成 __attribute__((at(0x08020400)))。
 * ========================================================================= */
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

/* ===========================================================================
 * 2. 向量表基址
 *
 * 用 constructor 在 C 库初始化阶段执行，早于 main()，
 * 因此 SystemClock_Config() 与任何外设初始化之前 VTOR 已就位。
 *
 * 前提：链接脚本里 .init_array 段被正常展开（Keil 默认工程已处理）。
 * ========================================================================= */
__attribute__((constructor))
static void iap_port_set_vtor(void)
{
    SCB_VTOR = IAP_APP_BASE;
}

/* ===========================================================================
 * 3. 运行期切升级模式
 *
 * 极简帧解析：只识别无负载的 CMD_ENTER_BOOT，其余字节直接忽略。
 * 帧结构见 docs/PROTOCOL_REFERENCE.md：AA 55 | SEQ(2) | CMD(1) | LEN(2) | CRC16(2)
 * ========================================================================= */
typedef enum
{
    S_SYNC0 = 0,
    S_SYNC1,
    S_HDR,
    S_CRC_L,
    S_CRC_H
} bc_state_t;

static bc_state_t s_state;
static uint8_t    s_hdr[5];      /* SEQ_L, SEQ_H, CMD, LEN_L, LEN_H */
static uint8_t    s_idx;
static uint8_t    s_crc_rx;

static uint16_t crc16_ccitt(const uint8_t *data, uint32_t len)
{
    uint16_t crc = 0xFFFFU;
    uint32_t i;
    uint8_t  bit;

    for (i = 0U; i < len; i++)
    {
        crc ^= (uint16_t)((uint16_t)data[i] << 8);
        for (bit = 0U; bit < 8U; bit++)
        {
            crc = ((crc & 0x8000U) != 0U) ? (uint16_t)((uint16_t)(crc << 1) ^ 0x1021U)
                                          : (uint16_t)(crc << 1);
        }
    }
    return crc;
}

static void enter_boot(void)
{
    /* 软复位不清 SRAM：把请求写进固定地址，BL 启动时消费 */
    *(volatile uint32_t *)BOOT_REQ_ADDR = BOOT_REQ_MAGIC;
    __DSB();

    HAL_Delay(10U);              /* 留时间让上位机收到回显 */
    NVIC_SystemReset();
}

void AppBootCmd_Feed(const uint8_t *data, uint32_t len)
{
    uint32_t i;
    uint16_t crc;

    if (data == NULL)
    {
        return;
    }

    for (i = 0U; i < len; i++)
    {
        uint8_t b = data[i];

        switch (s_state)
        {
        case S_SYNC0:
            if (b == 0xAAU)
            {
                s_state = S_SYNC1;
            }
            break;

        case S_SYNC1:
            if (b == 0x55U)
            {
                s_idx = 0U;
                s_state = S_HDR;
            }
            else if (b != 0xAAU)
            {
                s_state = S_SYNC0;
            }
            break;

        case S_HDR:
            s_hdr[s_idx] = b;
            s_idx = (uint8_t)(s_idx + 1U);
            if (s_idx >= 5U)
            {
                /* 只接受无负载的短帧，避免误判 */
                if ((((uint16_t)s_hdr[3] | ((uint16_t)s_hdr[4] << 8)) == 0U) &&
                    (s_hdr[2] == CMD_ENTER_BOOT))
                {
                    s_state = S_CRC_L;
                }
                else
                {
                    s_state = S_SYNC0;
                }
            }
            break;

        case S_CRC_L:
            s_crc_rx = b;
            s_state = S_CRC_H;
            break;

        case S_CRC_H:
            s_crc_rx = (uint8_t)s_crc_rx;
            crc = crc16_ccitt(s_hdr, 5U);
            if (((uint16_t)s_crc_rx | ((uint16_t)b << 8)) == crc)
            {
                enter_boot();    /* 不返回 */
            }
            s_state = S_SYNC0;
            break;

        default:
            s_state = S_SYNC0;
            break;
        }
    }
}
