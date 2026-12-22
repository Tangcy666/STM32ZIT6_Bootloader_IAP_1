/**
 * @file    iap_protocol.c
 * @brief   升级协议解析与命令处理
 */
#include "iap_protocol.h"
#include "boot.h"
#include "iap_crc.h"
#include "iap_flash.h"
#include "iap_image.h"
#include "iap_uart.h"
#include "boot_led.h"
#include "main.h"
#include <string.h>

#define IAP_BOOT_VERSION    0x0100U

typedef enum
{
    PS_HEAD0 = 0,
    PS_HEAD1,
    PS_SEQ_L,
    PS_SEQ_H,
    PS_CMD,
    PS_LEN_L,
    PS_LEN_H,
    PS_PAYLOAD,
    PS_CRC_L,
    PS_CRC_H
} parse_state_t;

static parse_state_t s_state;
static uint16_t      s_seq;
static uint16_t      s_len;
static uint16_t      s_idx;
static uint16_t      s_crc_rx;
static uint16_t      s_crc_run;
static uint8_t       s_cmd;
static uint8_t       s_payload[IAP_PAYLOAD_MAX];
static bool          s_activity;

/* 下载会话 */
static bool          s_dl_active;
static uint32_t      s_dl_total;
static uint32_t      s_dl_crc;
static uint32_t      s_dl_received;
static uint32_t      s_block_base;
static uint32_t      s_block_len;
static uint8_t       s_block[IAP_BLOCK_SIZE] __attribute__((aligned(32)));

static uint32_t get_u32(const uint8_t *p)
{
    return ((uint32_t)p[0]) | ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static void put_u32(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)(v & 0xFFU);
    p[1] = (uint8_t)((v >> 8) & 0xFFU);
    p[2] = (uint8_t)((v >> 16) & 0xFFU);
    p[3] = (uint8_t)((v >> 24) & 0xFFU);
}

static void send_frame(uint8_t cmd, uint16_t seq, const uint8_t *pl, uint16_t len)
{
    uint8_t  buf[IAP_PAYLOAD_MAX + 16U];
    uint16_t n = 0U;
    uint16_t crc;

    if (len > IAP_PAYLOAD_MAX)
    {
        return;
    }

    buf[n++] = IAP_FRAME_HEAD0;
    buf[n++] = IAP_FRAME_HEAD1;
    buf[n++] = (uint8_t)(seq & 0xFFU);
    buf[n++] = (uint8_t)(seq >> 8);
    buf[n++] = cmd;
    buf[n++] = (uint8_t)(len & 0xFFU);
    buf[n++] = (uint8_t)(len >> 8);
    if ((len > 0U) && (pl != NULL))
    {
        memcpy(&buf[n], pl, len);
        n = (uint16_t)(n + len);
    }

    crc = Iap_Crc16(&buf[2], (uint32_t)(n - 2U));   /* 覆盖 SEQ..PAYLOAD */
    buf[n++] = (uint8_t)(crc & 0xFFU);
    buf[n++] = (uint8_t)(crc >> 8);

    Iap_Uart_Send(buf, n);
}

static void reply_ack(uint16_t seq, const uint8_t *pl, uint16_t len)
{
    send_frame((uint8_t)(s_cmd | IAP_RSP_FLAG), seq, pl, len);
}

static void reply_nak(uint16_t seq, uint8_t err, uint32_t extra)
{
    uint8_t pl[5];

    pl[0] = err;
    put_u32(&pl[1], extra);
    send_frame((uint8_t)(s_cmd | IAP_RSP_FLAG), seq, pl, 5U);
}

static void handle_ping(uint16_t seq)
{
    uint8_t pl[4];

    pl[0] = (uint8_t)(IAP_BOOT_VERSION >> 8);
    pl[1] = (uint8_t)(IAP_BOOT_VERSION & 0xFFU);
    pl[2] = 'B';
    pl[3] = 'L';
    reply_ack(seq, pl, 4U);
}

static void handle_info(uint16_t seq)
{
    uint8_t pl[16];

    put_u32(&pl[0], IAP_APP_BASE);
    put_u32(&pl[4], IAP_APP_MAX_SIZE);
    put_u32(&pl[8], Iap_Image_Length());
    put_u32(&pl[12], Iap_Image_IsValid() ? 1U : 0U);
    reply_ack(seq, pl, 16U);
}

static void handle_begin(uint16_t seq, const uint8_t *pl, uint16_t len)
{
    uint32_t total;
    uint32_t crc;
    uint32_t sectors;
    uint8_t  out[4];

    if (len != 8U)
    {
        reply_nak(seq, IAP_ERR_PARAM, 0U);
        return;
    }
    total = get_u32(&pl[0]);
    crc   = get_u32(&pl[4]);
    if ((total == 0U) || (total > IAP_APP_MAX_SIZE))
    {
        reply_nak(seq, IAP_ERR_PARAM, IAP_APP_MAX_SIZE);
        return;
    }

    sectors = Iap_Flash_SectorsForLen(total);
    Boot_Led_Set(BOOT_LED_BUSY);            /* 擦除期间常亮（主循环停摆） */
    if (!Iap_Flash_EraseSectors(0U, sectors))
    {
        Boot_Led_Set(BOOT_LED_ERROR);
        reply_nak(seq, IAP_ERR_FLASH, 0U);
        return;
    }
    Boot_Led_Set(BOOT_LED_XFER);

    s_dl_active = true;
    s_dl_total  = total;
    s_dl_crc    = crc;
    s_dl_received = 0U;
    s_block_base  = 0U;
    s_block_len   = 0U;

    put_u32(out, sectors);
    reply_ack(seq, out, 4U);
}

/* 写入一个数据块。
 *
 * 首块（addr == IAP_APP_BASE）内含镜像头槽位 0x400..0x41F：
 * 跳过这 32 B FlashWord 不编程，留给 END 阶段校验通过后由
 * Iap_Image_WriteHeader() 一次写入 IMAP 头。
 *
 * STM32H7 的 Flash 以 32 B FlashWord 为编程单位并附带 ECC，同一 FlashWord
 * 不擦除不允许重复编程（数据只能 1→0，且 ECC 与本次编程的数据绑定）。
 * 早先先把头区写成 0xFF 再覆写 IMAP 头会造成同一 FlashWord 被编程两次，
 * 属于违规用法，故改为整块跳过、头区只在最后写一次。
 */
static bool flash_write_block(uint32_t addr, const uint8_t *data, uint32_t len)
{
    const uint32_t tail_off = IAP_HDR_OFFSET + 32U;

    if ((addr != IAP_APP_BASE) || (len <= IAP_HDR_OFFSET))
    {
        return Iap_Flash_Write(addr, data, len);
    }

    if (!Iap_Flash_Write(addr, data, IAP_HDR_OFFSET))
    {
        return false;
    }

    if (len <= tail_off)
    {
        return true;
    }

    return Iap_Flash_Write(addr + tail_off, data + tail_off, len - tail_off);
}

static void handle_data(uint16_t seq, const uint8_t *pl, uint16_t len)
{
    uint32_t offset;
    uint32_t dlen;
    uint8_t  out[4];

    if (!s_dl_active)
    {
        reply_nak(seq, IAP_ERR_STATE, 0U);
        return;
    }
    if (len < 4U)
    {
        reply_nak(seq, IAP_ERR_PARAM, 0U);
        return;
    }

    offset = get_u32(&pl[0]);
    dlen   = (uint32_t)(len - 4U);
    if (dlen > IAP_DATA_MAX)
    {
        reply_nak(seq, IAP_ERR_PARAM, 0U);
        return;
    }

    if (offset < s_dl_received)
    {
        /* 重复帧：告知主机已接收到的偏移，不重复写入 */
        put_u32(out, s_dl_received);
        reply_ack(seq, out, 4U);
        return;
    }
    if (offset > s_dl_received)
    {
        reply_nak(seq, IAP_ERR_OFFSET, s_dl_received);
        return;
    }
    if (((offset + dlen) > s_dl_total) || ((s_block_len + dlen) > IAP_BLOCK_SIZE))
    {
        reply_nak(seq, IAP_ERR_PARAM, s_dl_received);
        return;
    }

    memcpy(&s_block[s_block_len], &pl[4], dlen);
    s_block_len = (uint32_t)(s_block_len + dlen);
    s_dl_received = (uint32_t)(s_dl_received + dlen);

    if (s_block_len == IAP_BLOCK_SIZE)
    {
        /* 满 128 KB：先落盘，再回 ACK（主机在等 ACK，不会在此期间发送） */
        Boot_Led_Set(BOOT_LED_BUSY);        /* 编程期间常亮 */
        if (!flash_write_block(IAP_APP_BASE + s_block_base, s_block, IAP_BLOCK_SIZE))
        {
            s_dl_active = false;
            Boot_Led_Set(BOOT_LED_ERROR);
            reply_nak(seq, IAP_ERR_FLASH, s_block_base);
            return;
        }
        Boot_Led_Set(BOOT_LED_XFER);
        s_block_base = (uint32_t)(s_block_base + IAP_BLOCK_SIZE);
        s_block_len  = 0U;
    }

    put_u32(out, s_dl_received);
    reply_ack(seq, out, 4U);
}

static void handle_end(uint16_t seq, const uint8_t *pl, uint16_t len)
{
    uint32_t crc;
    uint32_t pad;
    uint32_t n;

    if (!s_dl_active)
    {
        reply_nak(seq, IAP_ERR_STATE, 0U);
        return;
    }
    if (len != 4U)
    {
        reply_nak(seq, IAP_ERR_PARAM, 0U);
        return;
    }
    crc = get_u32(&pl[0]);
    if (crc != s_dl_crc)
    {
        reply_nak(seq, IAP_ERR_CRC, 0U);
        return;
    }

    Boot_Led_Set(BOOT_LED_BUSY);            /* 尾块写入 / 校验 / 写头期间常亮 */

    /* 尾块不足 32 B 时补 0xFF */
    if (s_block_len > 0U)
    {
        pad = (32U - (s_block_len % 32U)) % 32U;
        n   = s_block_len + pad;
        if (pad > 0U)
        {
            memset(&s_block[s_block_len], 0xFF, pad);
        }
        if (!flash_write_block(IAP_APP_BASE + s_block_base, s_block, n))
        {
            s_dl_active = false;
            Boot_Led_Set(BOOT_LED_ERROR);
            reply_nak(seq, IAP_ERR_FLASH, s_block_base);
            return;
        }
        s_block_base = (uint32_t)(s_block_base + n);
        s_block_len  = 0U;
    }

    if (!Iap_Image_Verify(s_dl_total, s_dl_crc))
    {
        s_dl_active = false;
        Boot_Led_Set(BOOT_LED_ERROR);
        reply_nak(seq, IAP_ERR_CRC, 0U);
        return;
    }

    if (!Iap_Image_WriteHeader(s_dl_total, s_dl_crc, 0x00010000U))
    {
        s_dl_active = false;
        Boot_Led_Set(BOOT_LED_ERROR);
        reply_nak(seq, IAP_ERR_FLASH, IAP_HDR_ADDR);
        return;
    }

    s_dl_active = false;
    Boot_Led_Set(BOOT_LED_WAIT);            /* 回到等待命令状态 */
    reply_ack(seq, NULL, 0U);
}

static void handle_read(uint16_t seq, const uint8_t *pl, uint16_t len)
{
    uint32_t addr;
    uint16_t rlen;

    if (len != 6U)
    {
        reply_nak(seq, IAP_ERR_PARAM, 0U);
        return;
    }
    addr = get_u32(&pl[0]);
    rlen = (uint16_t)((uint16_t)pl[4] | ((uint16_t)pl[5] << 8));
    if ((rlen == 0U) || (rlen > 32U))
    {
        reply_nak(seq, IAP_ERR_PARAM, 32U);
        return;
    }
    reply_ack(seq, (const uint8_t *)(uintptr_t)addr, rlen);
}

static void dispatch(uint16_t seq, uint8_t cmd, const uint8_t *pl, uint16_t len)
{
    switch (cmd)
    {
    case IAP_CMD_PING:
        handle_ping(seq);
        break;

    case IAP_CMD_INFO:
        handle_info(seq);
        break;

    case IAP_CMD_BEGIN:
        handle_begin(seq, pl, len);
        break;

    case IAP_CMD_DATA:
        handle_data(seq, pl, len);
        break;

    case IAP_CMD_END:
        handle_end(seq, pl, len);
        break;

    case IAP_CMD_ABORT:
        s_dl_active = false;
        s_block_len = 0U;
        reply_ack(seq, NULL, 0U);
        break;

    case IAP_CMD_READ:
        handle_read(seq, pl, len);
        break;

    case IAP_CMD_REBOOT:
        reply_ack(seq, NULL, 0U);
        HAL_Delay(20U);
        NVIC_SystemReset();
        break;

    default:
        reply_nak(seq, IAP_ERR_PARAM, cmd);
        break;
    }
}

static void crc_add(uint8_t b)
{
    s_crc_run = Iap_Crc16Update(s_crc_run, &b, 1U);
}

static void feed(uint8_t b)
{
    switch (s_state)
    {
    case PS_HEAD0:
        if (b == IAP_FRAME_HEAD0)
        {
            s_state = PS_HEAD1;
        }
        break;

    case PS_HEAD1:
        if (b == IAP_FRAME_HEAD1)
        {
            s_state = PS_SEQ_L;
        }
        else if (b != IAP_FRAME_HEAD0)
        {
            s_state = PS_HEAD0;
        }
        break;

    case PS_SEQ_L:
        s_seq = b;
        s_crc_run = 0xFFFFU;
        crc_add(b);
        s_state = PS_SEQ_H;
        break;

    case PS_SEQ_H:
        s_seq = (uint16_t)(s_seq | ((uint16_t)b << 8));
        crc_add(b);
        s_state = PS_CMD;
        break;

    case PS_CMD:
        s_cmd = b;
        crc_add(b);
        s_state = PS_LEN_L;
        break;

    case PS_LEN_L:
        s_len = b;
        crc_add(b);
        s_state = PS_LEN_H;
        break;

    case PS_LEN_H:
        s_len = (uint16_t)(s_len | ((uint16_t)b << 8));
        crc_add(b);
        s_idx = 0U;
        if (s_len == 0U)
        {
            s_state = PS_CRC_L;
        }
        else if (s_len > IAP_PAYLOAD_MAX)
        {
            s_state = PS_HEAD0;      /* 超长帧丢弃 */
        }
        else
        {
            s_state = PS_PAYLOAD;
        }
        break;

    case PS_PAYLOAD:
        s_payload[s_idx] = b;
        s_idx = (uint16_t)(s_idx + 1U);
        crc_add(b);
        if (s_idx >= s_len)
        {
            s_state = PS_CRC_L;
        }
        break;

    case PS_CRC_L:
        s_crc_rx = b;
        s_state = PS_CRC_H;
        break;

    case PS_CRC_H:
        s_crc_rx = (uint16_t)(s_crc_rx | ((uint16_t)b << 8));
        s_state = PS_HEAD0;
        if (s_crc_rx == s_crc_run)
        {
            if ((s_cmd & IAP_RSP_FLAG) == 0U)
            {
                s_activity = true;
                dispatch(s_seq, s_cmd, s_payload, s_len);
            }
        }
        break;

    default:
        s_state = PS_HEAD0;
        break;
    }
}

void Iap_Protocol_Init(void)
{
    s_state = PS_HEAD0;
    s_seq = 0U;
    s_len = 0U;
    s_idx = 0U;
    s_crc_rx = 0U;
    s_crc_run = 0xFFFFU;
    s_cmd = 0U;
    s_activity = false;
    s_dl_active = false;
    s_dl_total = 0U;
    s_dl_crc = 0U;
    s_dl_received = 0U;
    s_block_base = 0U;
    s_block_len = 0U;
}

void Iap_Protocol_Poll(void)
{
    uint8_t  tmp[64];
    uint32_t n;
    uint32_t i;

    while ((n = Iap_Uart_Read(tmp, sizeof(tmp))) > 0U)
    {
        for (i = 0U; i < n; i++)
        {
            feed(tmp[i]);
        }
    }
}

bool Iap_Protocol_HasActivity(void)
{
    return s_activity;
}
