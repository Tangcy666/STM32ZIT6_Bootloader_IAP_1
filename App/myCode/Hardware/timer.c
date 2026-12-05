/**
 * @file    timer.c
 * @brief   定时器驱动模块
 * @details 使用TIM5实现1s定时，在定时器中断回调中切换LED状态
 *          CubeMX已配置TIM5: Prescaler=240-1, Period=1000000-1
 *          APB1定时器时钟=240MHz, 240MHz/240/1000000 = 1Hz (1s)
 */

#include "timer.h"

extern TIM_HandleTypeDef htim5;

/**
 * @brief   启动TIM5定时器中断
 */
void Timer5_Start(void)
{
    HAL_TIM_Base_Start_IT(&htim5);
}

/**
 * @brief   定时器周期溢出回调函数
 * @param   htim HAL定时器句柄指针
 * @note    TIM5每1s触发一次，切换LED状态
 */
void HAL_TIM_PeriodElapsedCallback(TIM_HandleTypeDef *htim)
{
    if (htim->Instance == TIM5)
    {
        HAL_GPIO_TogglePin(LED_GPIO_Port, LED_Pin);
    }
}
