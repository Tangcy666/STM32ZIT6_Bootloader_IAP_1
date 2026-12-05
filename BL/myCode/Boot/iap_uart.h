/**
 * @file    iap_uart.h
 * @brief   USART1 接收（DMA1_Stream1 循环写入 8 KB 暂存区）+ 阻塞发送
 * @note    采用循环 DMA 且不开启中断：主循环轮询 NDTR 计算写指针。
 *          DMA 写内存绕过 D-Cache，读取前必须 SCB_InvalidateDCache_by_Addr。
 */
#ifndef IAP_UART_H
#define IAP_UART_H

#include <stdint.h>

#define IAP_RX_STAGE_SIZE   8192U       /* 8 KB 接收暂存（可选 B 方案的 8 KB 块） */

/* 启动 DMA 循环接收 */
void Iap_Uart_Start(void);

/* 暂存区中可读字节数 */
uint32_t Iap_Uart_Available(void);

/* 取出最多 max_len 字节，返回实际取出的字节数 */
uint32_t Iap_Uart_Read(uint8_t *dst, uint32_t max_len);

/* 阻塞发送（ACK 帧几十字节，460800 下 < 1 ms） */
void Iap_Uart_Send(const uint8_t *data, uint32_t len);

#endif /* IAP_UART_H */
