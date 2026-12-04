#ifndef DAC_DMA_H
#define DAC_DMA_H

#include "main.h"
#include "arm_math.h"


/* 频率范围限制 */
#define FREQ_MIN 1.0f            // 最小频率 1Hz
#define FREQ_MAX 500000.0f       // 最大频率 500kHz

/* 定时器预分频后的时钟频率，单位 Hz */
#define TIMER_CLOCK_HZ 240000000UL

/* DAC波形最大采样点数 */
#define DAC_MAX_POINTS 1024

/* 触发DAC输出的定时器 */
#define dac_htimx htim2

/* DAC通道选择 */
#define DAC_CHANNEL_x DAC_CHANNEL_1

/* DAC句柄 */
#define dac_hdacx hdac1

/* 波形类型枚举 */
enum DAC_WAVEFORM_TYPE
{
  SINE,       // 正弦波
  SQUARE,     // 方波
  TRIANGLE,   // 三角波
  SAW,        // 锯齿波（上升）
  SAW_DOWN    // 锯齿波（下降）
};

/* DAC配置结构体 */
typedef struct
{
  uint16_t Point;  // 波形采样点数
} DAC_Config_t;

/* DAC DMA初始化 */
void DAC_DMA_Init(void);
/* 启动DAC DMA输出 */
void DAC_DMA_Start(void);
/* 停止DAC DMA输出 */
void DAC_DMA_Stop(void);
/**
 * @brief  改变DAC输出波形参数
 * @param  type: 波形类型（SINE/SQUARE/TRIANGLE/SAW/SAW_DOWN）
 * @param  Freq: 输出频率（Hz）
 * @param  Vpp: 峰峰值电压（V）
 * @param  offset: 直流偏置电压（V）
 * @param  duty: 占空比（仅方波有效，范围0.0~1.0）
 * @note   调用后需执行DAC_DMA_Start启动输出
 */
void DAC_DMA_ChangeOut(uint8_t type, uint32_t Freq, float Vpp, float offset, float duty);

#endif