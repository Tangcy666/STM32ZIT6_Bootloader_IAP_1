/**
 * @file    boot_led.c
 * @brief   状态指示实现（非阻塞轮询）
 */
#include "boot_led.h"
#include "main.h"

#define LED_WAIT_HALF_MS    100U
#define LED_XFER_HALF_MS    250U
#define LED_ERR_ON_MS       100U
#define LED_ERR_OFF_MS      900U

static BootLedMode_t s_mode;
static uint8_t       s_on;
static uint32_t      s_next;

static void led_apply(void)
{
    /* PG7 低电平点亮 */
    HAL_GPIO_WritePin(LED_GPIO_Port, LED_Pin, (s_on != 0U) ? GPIO_PIN_RESET : GPIO_PIN_SET);
}

void Boot_Led_Init(void)
{
    s_mode = BOOT_LED_WAIT;
    s_on = 0U;
    s_next = HAL_GetTick();
    led_apply();
}

void Boot_Led_Set(BootLedMode_t mode)
{
    if (mode == s_mode)
    {
        return;
    }
    s_mode = mode;
    s_next = HAL_GetTick();

    if (mode == BOOT_LED_BUSY)
    {
        s_on = 1U;              /* 阻塞期间保持常亮，主循环不再翻转 */
    }
    else
    {
        s_on = 0U;
    }
    led_apply();
}

void Boot_Led_Poll(void)
{
    uint32_t now = HAL_GetTick();

    if (s_mode == BOOT_LED_BUSY)
    {
        return;                 /* 常亮，无需翻转 */
    }
    if ((int32_t)(now - s_next) < 0)
    {
        return;
    }

    s_on = (uint8_t)(s_on == 0U);

    switch (s_mode)
    {
    case BOOT_LED_WAIT:
        s_next = now + LED_WAIT_HALF_MS;
        break;

    case BOOT_LED_XFER:
        s_next = now + LED_XFER_HALF_MS;
        break;

    case BOOT_LED_ERROR:
        s_next = now + ((s_on != 0U) ? LED_ERR_ON_MS : LED_ERR_OFF_MS);
        break;

    default:
        s_next = now + LED_WAIT_HALF_MS;
        break;
    }

    led_apply();
}
