/**
 * @file    boot_wdg.c
 * @brief   IWDG 初始化与喂狗
 * @note    LSI 约 32 kHz，PR=4(/64) 时计数频率 500 Hz，RLR=3000 → 6.0 s 典型超时；
 *          LSI 实际范围 17–47 kHz，对应约 11.3–4.1 s。最长阻塞操作为单扇区擦除
 *          （约 1 s，逐扇区喂狗）与 128 KB 整块编程（约 410 ms，按 8 KB 分段喂狗）。
 */
#include "boot_wdg.h"
#include "main.h"

#define IWDG_KEY_START      0x0000CCCCU
#define IWDG_KEY_UNLOCK     0x00005555U
#define IWDG_KEY_RELOAD     0x0000AAAAU

#define IWDG_PR_DIV64       4U          /* 分频 = 4 << PR = 64 */
#define IWDG_RELOAD_6S      3000U

static uint8_t s_active;

void Boot_Wdg_Start(void)
{
    uint32_t guard = 0x00100000U;

    if (s_active != 0U)
    {
        return;
    }

    /* LSI 是 IWDG 的时钟源，先确保它起振 */
    RCC->CSR |= RCC_CSR_LSION;
    while (((RCC->CSR & RCC_CSR_LSIRDY) == 0U) && (guard != 0U))
    {
        guard--;
    }

    IWDG1->KR  = IWDG_KEY_START;
    IWDG1->KR  = IWDG_KEY_UNLOCK;
    IWDG1->PR  = IWDG_PR_DIV64;
    IWDG1->RLR = IWDG_RELOAD_6S;

    /* 等待 PR/RLR 更新生效，否则新值可能未装载 */
    while ((IWDG1->SR & (IWDG_SR_PVU | IWDG_SR_RVU)) != 0U)
    {
    }

    IWDG1->KR = IWDG_KEY_RELOAD;
    s_active = 1U;
}

void Boot_Wdg_Feed(void)
{
    IWDG1->KR = IWDG_KEY_RELOAD;
}
