#include "DAC_DMA.h"

/* DAC输出波形数据表，存储12位DAC值（0~4095） */
static uint16_t out_table[DAC_MAX_POINTS] = {0};

/* DAC配置实例 */
DAC_Config_t DAC_Config = {.Point = 100};

/* 外部定时器和DAC句柄声明 */
extern TIM_HandleTypeDef dac_htimx;
extern DAC_HandleTypeDef dac_hdacx;

/**
 * @brief  生成正弦波数据表
 * @param  Vpp: 峰峰值电压（V）
 * @param  offset: 直流偏置电压（V）
 * @param  Point: 采样点数
 * @note   DAC为12位，输出范围0~4095对应0~3.3V
 */
void GenSineTable(float Vpp, float offset, uint16_t Point)
{
  float off = 4095 * (offset / 3.3f); // 转换为 DAC 输出值
  for (int i = 0; i < Point; i++)
  {
    float t = 2.0f * PI * i / Point;
    float v = 2047.5f * (arm_sin_f32(t) + 1.0f);
    v = (int16_t)(v * (Vpp / 3.3f) + off + 0.5f);
    if (v < 0)
      v = 0;
    if (v > 4095)
      v = 4095;
    out_table[i] = v;
  }
}

/**
 * @brief  生成方波数据表
 * @param  Vpp: 峰峰值电压（V）
 * @param  duty: 占空比（0.0~1.0）
 * @param  offset: 直流偏置电压（V）
 * @param  Point: 采样点数
 */
void GenSquareTable(float Vpp, float duty, float offset, uint16_t Point)
{
  float off = 4095 * (offset / 3.3f); // 转换为 DAC 输出值
  float temp;
  /* 占空比限制在0~1范围 */
  if (duty < 0.0f)
    duty = 0.0f;
  if (duty > 1.0f)
    duty = 1.0f;

  int high_len = (int)(Point * duty);

  for (int i = 0; i < Point; i++)
  {
    if (i < high_len)
    {
      /* 高电平部分 */
      if ((temp = (uint16_t)(4095 * (Vpp / 3.3f) + off + 0.5f)) < 4095)
        out_table[i] = temp;
      else
        out_table[i] = 4095;
    }
    else if ((temp = off) > 0)
      out_table[i] = (uint16_t)(temp + 0.5f); // 低电平
    else
      out_table[i] = 0;
  }
}

/**
 * @brief  生成三角波数据表
 * @param  Vpp: 峰峰值电压（V）
 * @param  offset: 直流偏置电压（V）
 * @param  Point: 采样点数
 * @note   波形先上升后下降，对称三角波
 */
void GenTriangleTable(float Vpp, float offset, uint16_t Point)
{
  float off = 4095 * (offset / 3.3f); // 转换为 DAC 输出值
  for (int i = 0; i < Point; i++)
  {
    float pos = (float)i / Point;
    float v;
    if (pos < 0.5f)
      v = 4095.0f * (pos * 2.0f); // 上升沿
    else
      v = 4095.0f * (2.0f - pos * 2.0f); // 下降沿

    v = (uint16_t)(v * (Vpp / 3.3f) + off + 0.5f);
    if (v < 0)
      v = 0;
    if (v > 4095)
      v = 4095;
    out_table[i] = v;
  }
}

/**
 * @brief  生成锯齿波数据表（可配置上升/下降比例）
 * @param  Vpp: 峰峰值电压（V）
 * @param  offset: 直流偏置电压（V）
 * @param  Point: 采样点数
 * @param  duty: 上升段占比（0.0~1.0），duty=1.0时为纯上升锯齿
 * @note   通过duty参数控制上升和下降段的比例
 */
void GenSawTable(float Vpp, float offset, uint16_t Point, float duty)
{
  if (Point == 0)
    return;

  /* 参数边界限制 */
  if (Vpp < 0.0f)
    Vpp = 0.0f;
  if (Vpp > 3.3f)
    Vpp = 3.3f;
  if (offset < 0.0f)
    offset = 0.0f;
  if (offset > 3.3f)
    offset = 3.3f;
  if (duty < 0.0f)
    duty = 0.0f;
  if (duty > 1.0f)
    duty = 1.0f;

  const float dac_full = 4095.0f;
  /* 把 offset 映射到 DAC 单位（这是最低点） */
  float off_dac = dac_full * (offset / 3.3f);

  /* 计算上升 / 下降的采样点数（上升至少 1 点） */
  uint32_t riseSamples = (uint32_t)(Point * duty + 0.5f);
  if (riseSamples == 0)
    riseSamples = 1;
  if (riseSamples > Point)
    riseSamples = Point;

  uint32_t fallSamples = Point - riseSamples; // 可能为 0

  /* 当 fallSamples == 0 时，整个周期都为上升（单向上升） */

  for (uint32_t i = 0; i < Point; i++)
  {
    float v_volt; /* 电压值，相对于基线 offset 的瞬时幅度（范围 0..Vpp） */

    if (i < riseSamples)
    {
      /* 上升段：线性从 0 -> Vpp */
      if (riseSamples == 1)
      {
        v_volt = Vpp; // 单点上升到顶
      }
      else
      {
        float t = (float)i / (float)(riseSamples - 1); // 0..1
        v_volt = t * Vpp;
      }
    }
    else
    {
      /* 下降段：线性从 Vpp -> 0 */
      if (fallSamples == 0)
      {
        v_volt = 0.0f;
      }
      else if (fallSamples == 1)
      {
        v_volt = 0.0f; // 只有一个下降点，直接回到基线
      }
      else
      {
        uint32_t idx = i - riseSamples;                  // 0 .. fallSamples-1
        float t = (float)idx / (float)(fallSamples - 1); // 0..1
        v_volt = (1.0f - t) * Vpp;                       // t=0 -> Vpp, t=1 -> 0
      }
    }

    /* 把 v_volt + offset 转为 DAC 单位 */
    float v_total_volt = offset + v_volt; // 0 .. offset+Vpp
    /* 如果超出 3.3V，则裁剪 */
    if (v_total_volt < 0.0f)
      v_total_volt = 0.0f;
    if (v_total_volt > 3.3f)
      v_total_volt = 3.3f;

    int32_t v_dac = (int32_t)(dac_full * (v_total_volt / 3.3f) + 0.5f);
    if (v_dac < 0)
      v_dac = 0;
    if (v_dac > 4095)
      v_dac = 4095;
    out_table[i] = (uint16_t)v_dac;
  }
}

/**
 * @brief  生成下降锯齿波数据表
 * @param  Vpp: 峰峰值电压（V）
 * @param  offset: 直流偏置电压（V）
 * @param  Point: 采样点数
 * @note   波形从最大值线性下降到最小值
 */
void GenSawDownTable(float Vpp, float offset, uint16_t Point)
{
  float off = 4095 * (0.5f / 3.3f); // 转换为 DAC 输出值
  for (int i = 0; i < Point; i++)
  {
    float pos = (float)i / Point;
    float v = 4095.0f * (1.0f - pos);
    out_table[i] = (uint16_t)(v * (Vpp / 3.3f) + off + 0.5f);
  }
}

/**
 * @brief  设置DAC输出更新频率
 * @param  freq_hz: 目标频率（Hz）
 * @param  Point: 波形采样点数
 * @retval 0-成功，-1-失败（ARR值超出范围）
 * @note   通过修改定时器ARR值来调整输出更新频率
 */
int8_t SetFreq(float freq_hz, uint16_t Point)
{
  /* 频率限制在允许范围内 */
  if (freq_hz < FREQ_MIN)
    freq_hz = FREQ_MIN;
  if (freq_hz > FREQ_MAX)
    freq_hz = FREQ_MAX;

  /* 计算 ARR：ARR = (定时器时钟 / 采样点数) / 目标频率 - 1 */
  float desired = (float)(TIMER_CLOCK_HZ / Point) / freq_hz - 1.0f;
  if (desired < 0.0f)
    desired = 0.0f;
  uint32_t arr = (uint32_t)(desired + 0.5f); // 四舍五入

  /* 安全检测（TIM2 为 32-bit） */
  if (arr > 0xFFFFFFFFUL)
    return -1;

  /* 配置定时器 */
  // HAL_TIM_Base_Stop(&dac_htimx);
  __HAL_TIM_SET_AUTORELOAD(&dac_htimx, arr);
  __HAL_TIM_SET_COUNTER(&dac_htimx, 0);
  /* 产生更新事件，使配置生效 */
  dac_htimx.Instance->EGR = TIM_EGR_UG;
  /* 重新启动定时器 */
  // HAL_TIM_Base_Start(&dac_htimx);

  return 0;
}

/**
 * @brief  根据参数生成波形数据表
 * @param  type: 波形类型（SINE/SQUARE/TRIANGLE/SAW/SAW_DOWN）
 * @param  Freq: 输出频率（Hz）
 * @param  Vpp: 峰峰值电压（V）
 * @param  offset: 直流偏置电压（V）
 * @param  duty: 占空比（仅方波和锯齿波有效）
 * @note   根据频率自动调整采样点数，频率越高点数越少
 */
void GenWaveform(uint8_t type, uint32_t Freq, float Vpp, float offset, float duty)
{
  /* 根据频率自动选择采样点数，保证波形质量 */
  // 10Mhz可以500khz的频率
  DAC_Config.Point = (uint16_t)(20000000 / Freq + 0.5f);
  if (DAC_Config.Point > DAC_MAX_POINTS)
    DAC_Config.Point = DAC_MAX_POINTS;
  if (DAC_Config.Point < 1)
    DAC_Config.Point = 1;

  /* 根据波形类型生成对应数据表 */
  if (type == SINE)
  {
    GenSineTable(Vpp, offset, DAC_Config.Point);
  }
  else if (type == SQUARE)
  {
    GenSquareTable(Vpp, duty, offset, DAC_Config.Point);
  }
  else if (type == TRIANGLE)
  {
    GenTriangleTable(Vpp, offset, DAC_Config.Point);
  }
  else if (type == SAW)
  {
    GenSawTable(Vpp, offset, DAC_Config.Point, duty);
  }
}

/**
 * @brief  DAC DMA初始化
 * @note   生成默认正弦波（10kHz，Vpp=1V，偏置0.5V）
 */
void DAC_DMA_Init(void)
{
  GenWaveform(SINE, 1000, 2, 0.5, 0.5);
  SetFreq(1000, DAC_Config.Point);
}

/**
 * @brief  启动DAC DMA输出
 * @note   启动定时器和DAC DMA通道，开始波形输出
 */
void DAC_DMA_Start(void)
{
  SCB_CleanDCache_by_Addr(out_table, DAC_Config.Point * 2);
  /* 启动DAC DMA输出 */
  HAL_DAC_Start_DMA(&dac_hdacx,
                    DAC_CHANNEL_x,
                    (uint32_t *)out_table,
                    DAC_Config.Point,
                    DAC_ALIGN_12B_R);
  /* 启动定时器 */
  HAL_TIM_Base_Start(&dac_htimx);
}

/**
 * @brief  停止DAC DMA输出
 */
void DAC_DMA_Stop(void)
{
  HAL_TIM_Base_Stop(&dac_htimx);
  HAL_DAC_Stop_DMA(&dac_hdacx, DAC_CHANNEL_x);
}

/**
 * @brief  改变DAC输出波形参数
 * @param  type: 波形类型
 * @param  Freq: 输出频率（Hz）
 * @param  Vpp: 峰峰值电压（V）
 * @param  offset: 直流偏置电压（V）
 * @param  duty: 占空比（仅方波和锯齿波有效）
 * @note   停止当前输出，重新生成波形数据并设置频率
 *         调用后需执行DAC_DMA_Start重新启动输出
 */
void DAC_DMA_ChangeOut(uint8_t type, uint32_t Freq, float Vpp, float offset, float duty)
{
  /* 停止当前DAC输出 */
  DAC_DMA_Stop();
  /* 重新生成波形数据表 */
  GenWaveform(type, Freq, Vpp, offset, duty);
  /* 设置输出更新频率 */
  SetFreq(Freq, DAC_Config.Point);
  /* 重新启动DAC输出 */
  DAC_DMA_Start();
}
