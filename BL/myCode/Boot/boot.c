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

    (void)HAL_UART_DeInit(&huart1);

    /* 把时钟树恢复到复位状态（SYSCLK=HSI、PLL/PLL2 关闭），
       否则 App 重新执行 SystemClock_Config / MspInit 时可能因时钟已配置而进入 Error_Handler。 */
    (void)HAL_RCC_DeInit();
    (void)HAL_DeInit();

    SysTick->CTRL = 0U;
    SysTick->LOAD = 0U;
    SysTick->VAL  = 0U;

    SCB_CleanInvalidateDCache();
    SCB_InvalidateICache();

    SCB->VTOR = base;           /* App 基址 0x08020000，512 B 对齐 */
    __DSB();
    __ISB();

    /* 切栈 + 开中断 + 跳转必须放在同一段汇编中：
       若写成 C 代码 "__set_MSP(sp); ((void(*)(void))rv)();"，
       编译器会在 MSR MSP 之后仍用 [sp,#x] 读取局部变量 rv，
       而此刻 SP 已指向 App 栈，取到的是未初始化内存（实测为 0），
       结果是 BLX 0 → INVSTATE 硬故障（CFSR=0x20000 / HFSR=0x40000000）。 */
    __ASM volatile(
        "msr   msp, %0  \n"
        "dsb            \n"
        "isb            \n"
        "cpsie i        \n"
        "bx    %1       \n"
        : : "r"(sp), "r"(rv)
    );
    __builtin_unreachable();
}
