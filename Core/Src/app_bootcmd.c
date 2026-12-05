/**
 * @file    app_bootcmd.c
 * @brief   极简帧解析：只识别 CMD_ENTER_BOOT，其余字节直接忽略
 */
#include "app_bootcmd.h"
#include "main.h"

#define CMD_ENTER_BOOT_LOCAL    0x40U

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
                    (s_hdr[2] == CMD_ENTER_BOOT_LOCAL))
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
