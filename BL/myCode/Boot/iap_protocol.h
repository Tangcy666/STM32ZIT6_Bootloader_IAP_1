/**
 * @file    iap_protocol.h
 * @brief   串口升级协议（0xAA55 帧 + CRC16）与升级状态机
 * @note    帧格式：AA 55 | SEQ(2) | CMD(1) | LEN(2) | PAYLOAD(LEN) | CRC16(2)
 *          应答帧 CMD 最高位置 1；窗口固定为 1（严格停止等待）。
 */
#ifndef IAP_PROTOCOL_H
#define IAP_PROTOCOL_H

#include <stdbool.h>
#include <stdint.h>

#define IAP_FRAME_HEAD0     0xAAU
#define IAP_FRAME_HEAD1     0x55U

#define IAP_PAYLOAD_MAX     1028U       /* offset(4) + 数据(≤1024) */
#define IAP_DATA_MAX        1024U
#define IAP_BLOCK_SIZE      131072U     /* 128 KB，与擦除扇区等大 */

/* 命令字 */
#define IAP_CMD_PING        0x01U
#define IAP_CMD_INFO        0x02U
#define IAP_CMD_BEGIN       0x10U
#define IAP_CMD_DATA        0x11U
#define IAP_CMD_END         0x12U
#define IAP_CMD_ABORT       0x13U
#define IAP_CMD_READ        0x20U
#define IAP_CMD_REBOOT      0x30U
#define IAP_RSP_FLAG        0x80U

/* 错误码 */
#define IAP_ERR_PARAM       0x01U
#define IAP_ERR_STATE       0x02U
#define IAP_ERR_CRC         0x03U
#define IAP_ERR_FLASH       0x04U
#define IAP_ERR_OFFSET      0x05U

void Iap_Protocol_Init(void);

/* 主循环调用：从 DMA 接收区取数据并解析处理 */
void Iap_Protocol_Poll(void);

/* 启动窗口判定：是否已收到过任何合法帧 */
bool Iap_Protocol_HasActivity(void);

#endif /* IAP_PROTOCOL_H */
