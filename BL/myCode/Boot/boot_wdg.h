/**
 * @file    boot_wdg.h
 * @brief   IWDG 看门狗（仅在驻留升级模式时启用）
 * @note    IWDG 一旦启动，除复位外无法停止；且跳转到 App 时不会自动关闭。
 *          因此本模块只在"确定不跳转"的分支里调用 Boot_Wdg_Start()，
 *          保证 App 不会继承一个需要喂狗的看门狗。
 */
#ifndef BOOT_WDG_H
#define BOOT_WDG_H

void Boot_Wdg_Start(void);
void Boot_Wdg_Feed(void);

#endif /* BOOT_WDG_H */
