/**
 * @file    boot_led.h
 * @brief   Bootloader 运行状态指示（PG7，低电平点亮）
 * @note    闪烁由主循环轮询驱动；擦除/编程为阻塞调用，期间主循环停摆，
 *          因此用"常亮"表示正在操作 Flash，用不同频率区分其余状态。
 */
#ifndef BOOT_LED_H
#define BOOT_LED_H

#include <stdint.h>

typedef enum
{
    BOOT_LED_WAIT = 0,      /* 等待命令：100 ms 翻转，约 5 Hz 快闪 */
    BOOT_LED_XFER,          /* 接收数据：250 ms 翻转，约 2 Hz */
    BOOT_LED_BUSY,          /* 擦除 / 编程 / 校验：常亮 */
    BOOT_LED_ERROR          /* 故障：亮 100 ms、灭 900 ms */
} BootLedMode_t;

void Boot_Led_Init(void);
void Boot_Led_Set(BootLedMode_t mode);
void Boot_Led_Poll(void);

#endif /* BOOT_LED_H */
