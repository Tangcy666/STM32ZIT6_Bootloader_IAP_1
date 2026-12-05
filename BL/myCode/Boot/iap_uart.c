/**
 * @file    iap_uart.c
 * @brief   USART1 接收：RXNE 中断写入 8 KB 环形缓冲；发送为阻塞方式
 * @note    初版的 DMA1_Stream1 循环接收在此硬件（DAPLink 板载 CH340）上未能验证通过，
 *          为优先保证链路可用改为中断接收。环形缓冲仍为 8 KB，对外接口不变，
 *          后续若确认 DMA 可用，只需替换本文件实现。
 */
#include "iap_uart.h"
#include "main.h"
#include "usart.h"
#include <string.h>

#define IAP_RX_RING_SIZE    8192U       /* 必须是 2 的幂 */
#define IAP_RX_RING_MASK    (IAP_RX_RING_SIZE - 1U)

static uint8_t           s_ring[IAP_RX_RING_SIZE];
static volatile uint32_t s_head;        /* 中断写 */
static volatile uint32_t s_tail;        /* 主循环读 */
static uint8_t           s_byte;

void Iap_Uart_Start(void)
{
    s_head = 0U;
    s_tail = 0U;

    __HAL_UART_CLEAR_OREFLAG(&huart1);
    (void)HAL_UART_Receive_IT(&huart1, &s_byte, 1U);
}

/* HAL 接收完成回调：入环形缓冲并重新挂接单字节接收 */
void HAL_UART_RxCpltCallback(UART_HandleTypeDef *huart)
{
    if (huart->Instance == USART1)
    {
        uint32_t next = (s_head + 1U) & IAP_RX_RING_MASK;
        if (next != s_tail)             /* 满则丢弃新字节 */
        {
            s_ring[s_head] = s_byte;
            s_head = next;
        }
        (void)HAL_UART_Receive_IT(&huart1, &s_byte, 1U);
    }
}

/* 串口错误：清标志并重新挂接，避免 ORE 后接收停摆 */
void HAL_UART_ErrorCallback(UART_HandleTypeDef *huart)
{
    if (huart->Instance == USART1)
    {
        __HAL_UART_CLEAR_OREFLAG(huart);
        (void)HAL_UART_Receive_IT(&huart1, &s_byte, 1U);
    }
}

uint32_t Iap_Uart_Available(void)
{
    return (s_head - s_tail) & IAP_RX_RING_MASK;
}

uint32_t Iap_Uart_Read(uint8_t *dst, uint32_t max_len)
{
    uint32_t n = Iap_Uart_Available();
    uint32_t first;

    if ((dst == NULL) || (max_len == 0U) || (n == 0U))
    {
        return 0U;
    }
    if (n > max_len)
    {
        n = max_len;
    }

    first = IAP_RX_RING_SIZE - s_tail;
    if (n <= first)
    {
        memcpy(dst, &s_ring[s_tail], n);
        s_tail = (s_tail + n) & IAP_RX_RING_MASK;
    }
    else
    {
        memcpy(dst, &s_ring[s_tail], first);
        memcpy(dst + first, s_ring, n - first);
        s_tail = n - first;
    }
    return n;
}

void Iap_Uart_Send(const uint8_t *data, uint32_t len)
{
    if ((data == NULL) || (len == 0U))
    {
        return;
    }
    (void)HAL_UART_Transmit(&huart1, (uint8_t *)data, (uint16_t)len, HAL_MAX_DELAY);
}
