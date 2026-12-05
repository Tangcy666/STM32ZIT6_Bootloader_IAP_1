/**
 * @file    iap_uart.c
 * @brief   USART1 循环 DMA 接收 + 阻塞发送
 */
#include "iap_uart.h"
#include "main.h"
#include "usart.h"
#include <string.h>

extern DMA_HandleTypeDef hdma_usart1_rx;

static uint8_t  s_rx_stage[IAP_RX_STAGE_SIZE] __attribute__((aligned(32)));
static uint32_t s_rd;

void Iap_Uart_Start(void)
{
    /* 清残留错误标志，避免上一帧数据造成 ORE */
    __HAL_UART_CLEAR_OREFLAG(&huart1);

    /* 关闭串口的 DMA 接收请求，配置完成后重新打开 */
    ATOMIC_CLEAR_BIT(huart1.Instance->CR3, USART_CR3_DMAR);

    (void)HAL_DMA_Start(&hdma_usart1_rx,
                        (uint32_t)(uintptr_t)&huart1.Instance->RDR,
                        (uint32_t)(uintptr_t)s_rx_stage,
                        IAP_RX_STAGE_SIZE);

    s_rd = 0U;
    ATOMIC_SET_BIT(huart1.Instance->CR3, USART_CR3_DMAR);
}

static uint32_t write_index(void)
{
    uint32_t ndtr = __HAL_DMA_GET_COUNTER(&hdma_usart1_rx);

    return (ndtr >= IAP_RX_STAGE_SIZE) ? 0U : (IAP_RX_STAGE_SIZE - ndtr);
}

uint32_t Iap_Uart_Available(void)
{
    uint32_t wr = write_index();

    return (wr >= s_rd) ? (wr - s_rd) : (IAP_RX_STAGE_SIZE - s_rd + wr);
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

    /* DMA 写入绕过缓存，读前失效整块暂存区 */
    SCB_InvalidateDCache_by_Addr((void *)s_rx_stage, (int32_t)IAP_RX_STAGE_SIZE);

    first = IAP_RX_STAGE_SIZE - s_rd;
    if (n <= first)
    {
        memcpy(dst, &s_rx_stage[s_rd], n);
        s_rd += n;
    }
    else
    {
        memcpy(dst, &s_rx_stage[s_rd], first);
        memcpy(dst + first, s_rx_stage, n - first);
        s_rd = n - first;
    }
    if (s_rd >= IAP_RX_STAGE_SIZE)
    {
        s_rd = 0U;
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
