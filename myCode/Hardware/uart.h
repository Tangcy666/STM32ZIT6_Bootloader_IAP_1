/**
 * @file    uart.h
 * @brief   串口驱动模块头文件
 * @details 提供串口通信的API接口，包括：
 *          - 阻塞/异步发送
 *          - DMA发送
 *          - 中断接收
 *          - 环形缓冲区管理
 */

#ifndef __UART_H
#define __UART_H

#include "main.h"
#include "string.h"
#include "ring_buffer.h"


/* 接收缓冲区大小 */
#define UART_RX_BUFFER_SIZE     256

/* 发送缓冲区大小 */
#define UART_TX_BUFFER_SIZE     256

/* 发送暂存区大小(单次DMA发送最大长度) */
#define UART_TX_TEMP_SIZE       64

/**
 * @brief   串口实例结构体
 */
typedef struct
{
    UART_HandleTypeDef *huart;                          /* HAL库串口句柄指针 */
    volatile uint8_t tx_busy;                           /* 发送忙标志(1:正在发送, 0:空闲) */
    uint16_t tx_size;                                   /* 发送数据长度 */
    Ring_Buffer_Instance_t rx_buffer_instance;          /* 接收环形缓冲区实例 */
    volatile uint8_t uart_rx_buffer_mem[UART_RX_BUFFER_SIZE]; /* 接收缓冲区内存 */
    uint8_t rx_data;                                    /* 单字节接收暂存区 */
    Ring_Buffer_Instance_t tx_buffer_instance;          /* 发送环形缓冲区实例 */
    volatile uint8_t uart_tx_buffer_mem[UART_TX_BUFFER_SIZE]; /* 发送缓冲区内存 */
    uint8_t tx_temp[UART_TX_TEMP_SIZE];                 /* 发送暂存区(DMA使用) */
} Uart_Instance_t;

/* 调试串口实例 */
extern Uart_Instance_t Uart_Debug;

/* HMI串口实例 */
extern Uart_Instance_t Uart_HMI;

/* 初始化串口实例 */
void Uart_Init(Uart_Instance_t *uart_instance);

/* 启动串口中断接收 */
void Uart_Start_Receive(Uart_Instance_t *uart_instance);

/* 阻塞发送字符串 */
void Uart_Send_String(Uart_Instance_t *uart_instance, char *str);

/* 通过DMA发送字符串 */
void Uart_Send_String_DMA(Uart_Instance_t *uart_instance, char *str);

/* 阻塞发送数据 */
void Uart_Send_Data(Uart_Instance_t *uart_instance, uint8_t *data, uint16_t len);

/* 通过DMA发送数据 */
void Uart_Send_Data_DMA(Uart_Instance_t *uart_instance, uint8_t *data, uint16_t len);

/* 写入发送环形缓冲区并启动发送 */
void Uart_Send_Data_To_Buffer(Uart_Instance_t *uart_instance, uint8_t *data, uint16_t len);

/* 写入字符串到发送环形缓冲区 */
void Uart_Send_String_To_Buffer(Uart_Instance_t *uart_instance, const char *str);

/* 查询发送是否忙 */
uint8_t Uart_IsTxBusy(Uart_Instance_t *uart_instance);

/* 发送完成回调函数 */
void Uart_TxCpltCallback(Uart_Instance_t *uart_instance);

/* 从接收缓冲区读取数据 */
uint16_t Uart_Read(Uart_Instance_t *uart_instance, uint8_t *data, uint16_t max_len);

/* 获取接收缓冲区中可读数据量 */
uint16_t Uart_GetAvailableData(Uart_Instance_t *uart_instance);

/* 带超时的数据读取 */
uint16_t Uart_ReadData_By_Timeout(Uart_Instance_t *uart_instance, uint8_t *buffer, uint16_t max_len);

/* 清空接收缓冲区 */
void Uart_Rxbuf_Clear(Uart_Instance_t *uart_instance);

/* 清空发送缓冲区 */
void Uart_Txbuf_Clear(Uart_Instance_t *uart_instance);

/* 获取发送缓冲区剩余空间 */
uint16_t Uart_GetTxSpace(Uart_Instance_t *uart_instance);

#endif
