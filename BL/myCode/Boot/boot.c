/**
 * @file    boot.c
 * @brief   校验镜像并跳转 App
 * @note    顺序不可调换：关中断 → 停 SysTick → 关外设 → 清 Cache → 设 VTOR → 设 MSP → 跳 Reset_Handler
 */
#include "boot.h"
#include "iap_flash.h"
#include "iap_image.h"
#include "main.h"
#include "usart.h"

extern DMA_HandleTypeDef hdma_usart1_rx;

bool Boot_AppValid(void)
{
    return Iap_Image_IsValid();
}

void Boot_JumpToApp(void)
{
    const uint32_t base = IAP_APP_BASE;
    uint32_t sp = *(volatile uint32_t *)base;
    uint32_t rv = *(volatile uint32_t *)(base + 4U);
    uint32_t i;

    /* 栈顶须在 DTCM 或 AXI SRAM，复位向量须在 App 区且 Thumb 位为 1 */
    if ((sp < 0x20000000U) || (sp > 0x24080000U))
    {
        return;
    }
    if ((rv < IAP_APP_BASE) || (rv >= (IAP_APP_BASE + IAP_APP_MAX_SIZE)))
    {
        return;
    }
    if ((rv & 1U) == 0U)
    {
        return;
    }

    __disable_irq();

    for (i = 0U; i < 8U; i++)
    {
        NVIC->ICER[i] = 0xFFFFFFFFU;
        NVIC->ICPR[i] = 0xFFFFFFFFU;
    }
    SysTick->CTRL = 0U;

    (void)HAL_UART_DeInit(&huart1);
    (void)HAL_DMA_DeInit(&hdma_usart1_rx);

    SCB_CleanInvalidateDCache();
    SCB_InvalidateICache();

    SCB->VTOR = base;           /* App 基址 0x08020000，512 B 对齐 */
    __DSB();
    __ISB();

    __set_MSP(sp);
    __DSB();
    __ISB();

    ((void (*)(void))rv)();     /* 跳 Reset_Handler，不是 main */
}
