/**
 * @file    iap_app_port.c
 * @brief   普通工程接入 STM32H743 IAP Bootloader 的唯一源文件
 *
 * 用法：把本文件与 iap_app_port.h 加入 Keil 工程；
 *       在串口收包路径调用一次 AppBootCmd_Feed(rx_buf, rx_len);
 *       把 IROM 起始地址改为 0x08020000、大小改为 0x1E0000。
 * 除此之外不需要修改 main.c 或任何 CubeMX 生成代码。
 *
 * 本文件承担四件事：
 *
 *   1. 在 0x08020400 放置 32 B 镜像头槽位，内容为 "KEIL" + 0xFF。
 *      Bootloader 以此识别"该镜像由调试器直烧"，只做向量表检查即放行。
 *      经串口 IAP 安装时，Bootloader 会先把这 32 B 清成 0xFF，再写入 IMAP 头。
 *
 *   2. 在 main() 之前把 SCB->VTOR 指向 0x08020000，替代在 Keil 里添加
 *      VECT_TAB_OFFSET / USER_VECT_TAB_ADDRESS 宏定义的做法。
 *      这样用调试器直接启动 App 时，中断向量表也指向正确位置。
 *
 *   3. 运行期监听 IAP 串口命令（与 Bootloader 同一帧格式）：
 *        PING       (0x01) 回 4 字节版本 + "AP"，让主机直接确认 App 在线；
 *        REBOOT     (0x30) 回 ACK 后软复位，正常重启回到 App；
 *        ENTER_BOOT (0x40) 写请求标志到固定 RAM 地址后软复位，
 *                          Bootloader 启动时读取该标志，命中则驻留升级模式。
 *
 *   4. 解析器为流式状态机：带负载帧只参与 CRC 计算、不缓存负载，
 *      其他合法帧静默忽略；应答统一从 app_tx() 发出。
 *
 * 协议常量若需调整，见 docs/PROTOCOL_REFERENCE.md；改动时须与 BL 及上位机同步。
 */
#include "iap_app_port.h"
#include "main.h"
#include "uart.h"

/* ---------------------------------------------------------------------------
 * 与 Bootloader 共用的布局常量（改动须与 BL/myCode/Boot/iap_image.h 一致）
 * ------------------------------------------------------------------------- */
#define IAP_APP_BASE        0x08020000U
#define IAP_HDR_OFFSET      0x400U
#define IAP_HDR_ADDR        (IAP_APP_BASE + IAP_HDR_OFFSET)
#define IAP_HDR_SIZE        32U

#define IAP_HDR_MAGIC_KEIL  0x4C49454BU     /* "KEIL"，小端写入即 4B 45 49 4C */

#define SCB_VTOR            (*(volatile uint32_t *)0xE000ED08U)

#define APP_FRAME_HEAD0     0xAAU
#define APP_FRAME_HEAD1     0x55U
#define APP_RSP_FLAG        0x80U
#define APP_PAYLOAD_MAX     2052U           /* 与 BL IAP_PAYLOAD_MAX 一致 */
#define APP_REBOOT_DELAY_MS 20U             /* 回 ACK 后等待发送完成再复位 */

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
 * 3. 帧收发辅助
 * ========================================================================= */

/* 唯一与具体串口驱动耦合的地方：换工程时只改这里 */
static void app_tx(const uint8_t *data, uint16_t len)
{
    Uart_Send_Data(&Uart_Debug, (uint8_t *)data, len);
}

static uint16_t crc16_update(uint16_t crc, uint8_t b)
{
    uint8_t bit;

    crc ^= (uint16_t)((uint16_t)b << 8);
    for (bit = 0U; bit < 8U; bit++)
    {
        crc = ((crc & 0x8000U) != 0U) ? (uint16_t)((uint16_t)(crc << 1) ^ 0x1021U)
                                      : (uint16_t)(crc << 1);
    }
    return crc;
}

static uint16_t crc16_ccitt(const uint8_t *data, uint32_t len)
{
    uint16_t crc = 0xFFFFU;

    while (len-- > 0U)
    {
        crc = crc16_update(crc, *data++);
    }
    return crc;
}

/* 发送应答帧：AA 55 | SEQ | CMD|0x80 | LEN | PAYLOAD | CRC16。
 * 本模块只应答短负载（PING 4 B / 空 ACK），13 B 栈缓冲足够。 */
static void reply_frame(uint16_t seq, uint8_t cmd, const uint8_t *pl, uint16_t len)
{
    uint8_t  buf[16];
    uint16_t n = 0U;
    uint16_t i;
    uint16_t crc;

    if (len > 4U)
    {
        return;
    }

    buf[n++] = APP_FRAME_HEAD0;
    buf[n++] = APP_FRAME_HEAD1;
    buf[n++] = (uint8_t)(seq & 0xFFU);
    buf[n++] = (uint8_t)(seq >> 8);
    buf[n++] = (uint8_t)(cmd | APP_RSP_FLAG);
    buf[n++] = (uint8_t)(len & 0xFFU);
    buf[n++] = (uint8_t)(len >> 8);
    for (i = 0U; i < len; i++)
    {
        buf[n++] = pl[i];
    }

    crc = crc16_ccitt(&buf[2], (uint32_t)(n - 2U));
    buf[n++] = (uint8_t)(crc & 0xFFU);
    buf[n++] = (uint8_t)(crc >> 8);

    app_tx(buf, n);
}

/* ===========================================================================
 * 4. 命令动作
 * ========================================================================= */

/* 进入 Bootloader：写请求标志，BL 启动时消费后驻留升级模式 */
static void enter_boot(void)
{
    /* 软复位不清 SRAM：把请求写进固定地址，BL 启动时消费 */
    *(volatile uint32_t *)BOOT_REQ_ADDR = BOOT_REQ_MAGIC;
    __DSB();

    HAL_Delay(10U);              /* 留时间让上位机收到回显 */
    NVIC_SystemReset();
}

/* 普通重启：不写标志，复位后 BL 启动窗口超时自动跳回 App */
static void app_reboot(void)
{
    NVIC_SystemReset();
}

static void handle_frame(uint16_t seq, uint8_t cmd, uint16_t len)
{
    /* 忽略应答帧（CMD 最高位为 1） */
    if ((cmd & APP_RSP_FLAG) != 0U)
    {
        return;
    }

    switch (cmd)
    {
    case CMD_PING:
        if (len == 0U)
        {
            uint8_t pl[4];
            pl[0] = (uint8_t)(APP_PORT_VERSION >> 8);
            pl[1] = (uint8_t)(APP_PORT_VERSION & 0xFFU);
            pl[2] = (uint8_t)'A';
            pl[3] = (uint8_t)'P';
            reply_frame(seq, cmd, pl, 4U);
        }
        break;

    case CMD_REBOOT:
        if (len == 0U)
        {
            reply_frame(seq, cmd, NULL, 0U);
            HAL_Delay(APP_REBOOT_DELAY_MS);
            app_reboot();
        }
        break;

    case CMD_ENTER_BOOT:
        if (len == 0U)
        {
            enter_boot();        /* 不返回 */
        }
        break;

    default:
        /* 未支持的命令（INFO / BEGIN / DATA / END / READ 等）静默忽略 */
        break;
    }
}

/* ===========================================================================
 * 5. 有状态流式解析（增量投喂）
 *
 * 状态机跨调用保持，可一次投喂整帧，也可逐字节或任意分块：
 *
 *   S_SYNC0 --AA--> S_SYNC1 --55--> SEQ_L .. LEN_H --LEN==0--> CRC_L --> CRC_H
 *                                          \--LEN>0--> PAYLOAD(只算 CRC)--> CRC_L
 *
 * CRC 覆盖 SEQ..PAYLOAD；校验通过后交给 handle_frame()。
 * 任一处失配即回到 S_SYNC0 重新同步；LEN > 2052 的帧丢弃。
 * ========================================================================= */
typedef enum
{
    S_SYNC0 = 0,
    S_SYNC1,
    S_SEQ_L,
    S_SEQ_H,
    S_CMD,
    S_LEN_L,
    S_LEN_H,
    S_PAYLOAD,
    S_CRC_L,
    S_CRC_H
} bc_state_t;

static bc_state_t s_state;
static uint16_t   s_seq;
static uint8_t    s_cmd;
static uint16_t   s_len;
static uint16_t   s_idx;
static uint8_t    s_crc_rx;
static uint16_t   s_crc_run;

void AppBootCmd_Feed(const uint8_t *data, uint32_t len)
{
    uint32_t i;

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
            if (b == APP_FRAME_HEAD0)
            {
                s_state = S_SYNC1;
            }
            break;

        case S_SYNC1:
            if (b == APP_FRAME_HEAD1)
            {
                s_crc_run = 0xFFFFU;
                s_state = S_SEQ_L;
            }
            else if (b != APP_FRAME_HEAD0)
            {
                s_state = S_SYNC0;
            }
            break;

        case S_SEQ_L:
            s_seq = b;
            s_crc_run = crc16_update(s_crc_run, b);
            s_state = S_SEQ_H;
            break;

        case S_SEQ_H:
            s_seq = (uint16_t)(s_seq | ((uint16_t)b << 8));
            s_crc_run = crc16_update(s_crc_run, b);
            s_state = S_CMD;
            break;

        case S_CMD:
            s_cmd = b;
            s_crc_run = crc16_update(s_crc_run, b);
            s_state = S_LEN_L;
            break;

        case S_LEN_L:
            s_len = b;
            s_crc_run = crc16_update(s_crc_run, b);
            s_state = S_LEN_H;
            break;

        case S_LEN_H:
            s_len = (uint16_t)(s_len | ((uint16_t)b << 8));
            s_crc_run = crc16_update(s_crc_run, b);
            s_idx = 0U;
            if (s_len == 0U)
            {
                s_state = S_CRC_L;
            }
            else if (s_len > APP_PAYLOAD_MAX)
            {
                s_state = S_SYNC0;      /* 超长帧丢弃 */
            }
            else
            {
                s_state = S_PAYLOAD;
            }
            break;

        case S_PAYLOAD:
            s_crc_run = crc16_update(s_crc_run, b);
            s_idx = (uint16_t)(s_idx + 1U);
            if (s_idx >= s_len)
            {
                s_state = S_CRC_L;
            }
            break;

        case S_CRC_L:
            s_crc_rx = b;
            s_state = S_CRC_H;
            break;

        case S_CRC_H:
        {
            uint16_t crc_rx = (uint16_t)((uint16_t)s_crc_rx | ((uint16_t)b << 8));
            s_state = S_SYNC0;
            if (crc_rx == s_crc_run)
            {
                handle_frame(s_seq, s_cmd, s_len);
            }
            break;
        }

        default:
            s_state = S_SYNC0;
            break;
        }
    }
}

/* ===========================================================================
 * 6. 无状态开头校验（整块传入且命令位于数据开头时使用）
 *
 * 只解析无负载帧（整帧 9 字节）：
 *   AA 55 | SEQ(2) | CMD(1) | LEN=0(2) | CRC16(2)
 * 校验通过后调用与 Feed 相同的 handle_frame()。
 * ========================================================================= */
#define APP_SHORT_FRAME_LEN 9U

void AppBootCmd_Check(const uint8_t *buf, uint32_t len)
{
    uint16_t seq;
    uint16_t plen;
    uint16_t crc_rx;
    uint16_t crc_calc;

    if ((buf == NULL) || (len < APP_SHORT_FRAME_LEN))
    {
        return;
    }

    if ((buf[0] != APP_FRAME_HEAD0) || (buf[1] != APP_FRAME_HEAD1))
    {
        return;
    }

    plen = (uint16_t)((uint16_t)buf[5] | ((uint16_t)buf[6] << 8));
    if (plen != 0U)
    {
        return;     /* 带负载命令不在此无状态入口处理 */
    }

    crc_rx = (uint16_t)((uint16_t)buf[7] | ((uint16_t)buf[8] << 8));
    crc_calc = crc16_ccitt(&buf[2], 5U);
    if (crc_rx != crc_calc)
    {
        return;
    }

    seq = (uint16_t)((uint16_t)buf[2] | ((uint16_t)buf[3] << 8));
    handle_frame(seq, buf[4], 0U);
}
