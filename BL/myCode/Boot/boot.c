/**
 * @file    boot.c
 * @brief   校验镜像并跳转 App
 * @note    跳转前把环境恢复到"上电态"，顺序不可调换：
 *          关中断 → 停 SysTick/清 NVIC → 关 BL 外设 → 复位所有外设寄存器
 *          → 时钟树回复位态 → 清复位标志 → 清 Cache → 设 VTOR → 切栈跳转
 */
#include "boot.h"
#include "iap_flash.h"
#include "iap_image.h"
#include "main.h"
#include "usart.h"

/**
 * @brief 复位 BL 实际使用过的外设（USART1 / DMA1 / GPIOA / GPIOG）
 * @note  不做"全网复位"：一次性置位 AHB/APB 全部 RSTR 会连带 PWR、RTC 等域一起复位，
 *        在跳转路径上实测会触发复位循环（CPU 仍在高频，电压档位被打回默认）。
 *        只针对 BL 打开过的外设复位，既能把环境还给 App，又不会波及系统级寄存器。
 */
static void reset_used_peripherals(void)
{
    RCC->APB2RSTR |= RCC_APB2RSTR_USART1RST;
    RCC->AHB1RSTR |= RCC_AHB1RSTR_DMA1RST;
    RCC->AHB4RSTR |= (RCC_AHB4RSTR_GPIOARST | RCC_AHB4RSTR_GPIOGRST);
    __DSB();

    RCC->APB2RSTR &= ~RCC_APB2RSTR_USART1RST;
    RCC->AHB1RSTR &= ~RCC_AHB1RSTR_DMA1RST;
    RCC->AHB4RSTR &= ~(RCC_AHB4RSTR_GPIOARST | RCC_AHB4RSTR_GPIOGRST);
    __DSB();
}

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

    /* 1) 停 SysTick，关全部 NVIC 通道并清挂起 */
    SysTick->CTRL = 0U;
    SysTick->LOAD = 0U;
    SysTick->VAL  = 0U;
    for (i = 0U; i < 8U; i++)
    {
        NVIC->ICER[i] = 0xFFFFFFFFU;
        NVIC->ICPR[i] = 0xFFFFFFFFU;
    }
    SCB->ICSR = SCB_ICSR_PENDSVCLR_Msk | SCB_ICSR_PENDSTCLR_Msk;

    /* 2) 关闭 BL 打开过的外设（含其 GPIO 与 DMA 配置） */
    (void)HAL_UART_DeInit(&huart1);

    /* 3) 先把时钟树降到复位态（SYSCLK=HSI 64 MHz、PLL/PLL2 关闭）。
          这一步必须在外设复位之前：复位外设会同时把 PWR 的电压档位打回默认，
          若此时 CPU 仍在 480 MHz 上运行，会立即锁死并触发系统复位（表现为复位循环）。 */
    (void)HAL_RCC_DeInit();
    (void)HAL_DeInit();

    /* 4) BL 用过的外设回到复位态（此时已在 64 MHz，安全） */
    reset_used_peripherals();

    /* 5) 清复位原因标志，App 看到的是"干净"的 RCC 状态 */
    __HAL_RCC_CLEAR_RESET_FLAGS();

    /* 6) Cache：把 BL 留下的脏行写回并失效，避免 App 读到旧数据 */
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
