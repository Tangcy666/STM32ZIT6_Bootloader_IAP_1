/**
 * @file    iap_app_port.h
 * @brief   App 接入 STM32H743 IAP Bootloader 的对外接口
 *
 * 只需把 iap_app_port.c 与 iap_app_port.h 加入工程，并在串口收包路径调用
 * AppBootCmd_Feed()，再把 IROM 起始地址改为 0x08020000、大小改为 0x1E0000。
 */
#ifndef IAP_APP_PORT_H
#define IAP_APP_PORT_H

#include <stdint.h>

/* ---------------------------------------------------------------------------
 * 与 Bootloader 共用的约定，改动须与 BL 及上位机同步
 * ------------------------------------------------------------------------- */
#define BOOT_REQ_ADDR       0x2001FFF0U     /* DTCM 顶部 4 B，不经 Cache */
#define BOOT_REQ_MAGIC      0xB00710ADU     /* 请求魔数 */
#define CMD_ENTER_BOOT      0x40U           /* 进入升级模式命令字 */

/**
 * @brief  投喂串口收到的原始字节，识别"进入升级模式"命令
 * @param  data  本次新收到的字节（不是缓冲区全量）
 * @param  len   字节数
 * @note   命中 CMD_ENTER_BOOT 时写入请求标志并软复位，**不返回**。
 *         内部自带帧同步与 CRC16 校验，调用方无需先解析协议。
 *         未命中时立即返回，可在主循环中逐帧调用。
 */
void AppBootCmd_Feed(const uint8_t *data, uint32_t len);

#endif /* IAP_APP_PORT_H */
