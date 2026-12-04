/**
 * @file    uart.c
 * @brief   串口驱动模块
 * @details 实现串口的DMA发送和中断接收功能，使用环形缓冲区存储收发数据
 */

#include "uart.h"

extern UART_HandleTypeDef huart1;
extern UART_HandleTypeDef huart3;

Uart_Instance_t Uart_Debug = {
    .huart = &huart1,
};
Uart_Instance_t Uart_HMI = {
    .huart = &huart3,
};

/**
 * @brief   初始化串口实例
 * @param   uart_instance 串口实例指针
 */
void Uart_Init(Uart_Instance_t *uart_instance)
{
  /* 初始化接收缓冲区 */
  memset((void *)uart_instance->uart_rx_buffer_mem, 0, UART_RX_BUFFER_SIZE);
  Ring_Buffer_Init(&uart_instance->rx_buffer_instance, (uint8_t *)uart_instance->uart_rx_buffer_mem, UART_RX_BUFFER_SIZE);

  /* 初始化发送缓冲区 */
  memset((void *)uart_instance->uart_tx_buffer_mem, 0, UART_TX_BUFFER_SIZE);
  Ring_Buffer_Init(&uart_instance->tx_buffer_instance, (uint8_t *)uart_instance->uart_tx_buffer_mem, UART_TX_BUFFER_SIZE);

  /* 初始化发送状态 */
  uart_instance->tx_size = 0;
  uart_instance->tx_busy = 0;
}

/**
 * @brief   启动串口中断接收
 * @param   uart_instance 串口实例指针
 */
void Uart_Start_Receive(Uart_Instance_t *uart_instance)
{
  HAL_UART_Receive_IT(uart_instance->huart, &uart_instance->rx_data, 1);
}

/**
 * @brief   阻塞发送字符串
 * @param   uart_instance 串口实例指针
 * @param   str 要发送的字符串指针
 */
void Uart_Send_String(Uart_Instance_t *uart_instance, char *str)
{
  if (str == NULL)
    return;

  HAL_UART_Transmit(uart_instance->huart, (uint8_t *)str, strlen(str), HAL_MAX_DELAY);
}

/**
 * @brief   通过DMA发送字符串
 * @param   uart_instance 串口实例指针
 * @param   str 要发送的字符串指针
 */
void Uart_Send_String_DMA(Uart_Instance_t *uart_instance, char *str)
{
  if (str == NULL)
    return;

  Uart_Send_Data_DMA(uart_instance, (uint8_t *)str, strlen(str));
}

/**
 * @brief   阻塞发送数据
 * @param   uart_instance 串口实例指针
 * @param   data 数据指针
 * @param   len 数据长度
 */
void Uart_Send_Data(Uart_Instance_t *uart_instance, uint8_t *data, uint16_t len)
{
  HAL_UART_Transmit(uart_instance->huart, data, len, HAL_MAX_DELAY);
}

/**
 * @brief   通过DMA发送数据
 * @param   uart_instance 串口实例指针
 * @param   data 数据指针
 * @param   len 数据长度
 */
void Uart_Send_Data_DMA(Uart_Instance_t *uart_instance, uint8_t *data, uint16_t len)
{
  uart_instance->tx_size = len;
  uart_instance->tx_busy = 1;
  SCB_CleanDCache_by_Addr(data, len);
  HAL_UART_Transmit_DMA(uart_instance->huart, data, len);
}

/**
 * @brief   尝试发送下一批数据
 * @param   uart_instance 串口实例指针
 * @note    从发送环形缓冲区读取数据并启动DMA发送
 */
static void Uart_Try_Send_Next(Uart_Instance_t *uart_instance)
{
  uint16_t count;

  /* 检查发送缓冲区是否有数据 */
  count = Ring_Buffer_Count(&uart_instance->tx_buffer_instance);
  if (count == 0)
  {
    uart_instance->tx_busy = 0;
    return;
  }

  /* 限制单次发送长度 */
  if (count > UART_TX_TEMP_SIZE)
  {
    count = UART_TX_TEMP_SIZE;
  }

  /* 从环形缓冲区读取数据到暂存区 */
  Ring_Buffer_Get_Multiple(&uart_instance->tx_buffer_instance, uart_instance->tx_temp, count);

  /* 启动DMA发送 */
  uart_instance->tx_size = count;
  uart_instance->tx_busy = 1;
  SCB_CleanDCache_by_Addr(uart_instance->tx_temp, UART_TX_TEMP_SIZE);
  HAL_UART_Transmit_DMA(uart_instance->huart, uart_instance->tx_temp, count);
}

/**
 * @brief   写入发送环形缓冲区并启动发送
 * @param   uart_instance 串口实例指针
 * @param   data 数据指针
 * @param   len 数据长度
 * @note    数据先写入环形缓冲区，如果当前空闲则立即启动发送
 */
void Uart_Send_Data_To_Buffer(Uart_Instance_t *uart_instance, uint8_t *data, uint16_t len)
{
  if (data == NULL || len == 0)
    return;

  /* 写入发送环形缓冲区 */
  Ring_Buffer_Put_Multiple(&uart_instance->tx_buffer_instance, data, len);

  /* 如果当前空闲，启动发送 */
  if (uart_instance->tx_busy == 0)
  {
    Uart_Try_Send_Next(uart_instance);
  }
}

/**
 * @brief   写入字符串到发送环形缓冲区
 * @param   uart_instance 串口实例指针
 * @param   str 字符串指针
 */
void Uart_Send_String_To_Buffer(Uart_Instance_t *uart_instance, const char *str)
{
  if (str == NULL)
    return;

  Uart_Send_Data_To_Buffer(uart_instance, (uint8_t *)str, strlen(str));
}

/**
 * @brief   查询发送是否忙
 * @param   uart_instance 串口实例指针
 * @return  1: 忙  0: 空闲
 */
uint8_t Uart_IsTxBusy(Uart_Instance_t *uart_instance)
{
  return uart_instance->tx_busy;
}

/**
 * @brief   发送完成回调函数
 * @param   uart_instance 串口实例指针
 * @note    DMA发送完成后由HAL回调调用，继续发送缓冲区中的数据
 */
void Uart_TxCpltCallback(Uart_Instance_t *uart_instance)
{
  uart_instance->tx_size = 0;

  /* 尝试发送下一批数据 */
  Uart_Try_Send_Next(uart_instance);
}

/**
 * @brief   从接收缓冲区读取数据
 * @param   uart_instance 串口实例指针
 * @param   data 数据存储缓冲区指针
 * @param   max_len 最大读取长度
 * @return  实际读取的数据长度
 */
uint16_t Uart_Read(Uart_Instance_t *uart_instance, uint8_t *data, uint16_t max_len)
{
  return Ring_Buffer_Get_Multiple(&uart_instance->rx_buffer_instance, data, max_len);
}

/**
 * @brief   获取接收缓冲区中可读数据量
 * @param   uart_instance 串口实例指针
 * @return  可读数据字节数
 */
uint16_t Uart_GetAvailableData(Uart_Instance_t *uart_instance)
{
  return Ring_Buffer_Count(&uart_instance->rx_buffer_instance);
}

/**
 * @brief   带超时的数据读取
 * @param   uart_instance 串口实例指针
 * @param   buffer 数据存储缓冲区指针
 * @param   max_len 最大读取长度
 * @return  实际读取的数据长度
 */
uint16_t Uart_ReadData_By_Timeout(Uart_Instance_t *uart_instance, uint8_t *buffer, uint16_t max_len)
{
  uint16_t len = 0;
  int16_t count = 0;
  uint16_t buffer_index = Uart_Read(uart_instance, buffer, max_len);
  while (1)
  {
    len = Uart_GetAvailableData(uart_instance);
    if (len + buffer_index >= max_len)
    {
      break;
    }
    if (len > 0)
    {
      Uart_Read(uart_instance, buffer + buffer_index, len);
      buffer_index += len;
      count = 5;
    }
    else
    {
      count--;
      if (count <= 0)
      {
        break;
      }
    }

    HAL_Delay(1);
  }

  return buffer_index;
}

/**
 * @brief   清空接收缓冲区
 * @param   uart_instance 串口实例指针
 */
void Uart_Rxbuf_Clear(Uart_Instance_t *uart_instance)
{
  Ring_Buffer_Clear(&uart_instance->rx_buffer_instance);
}

/**
 * @brief   清空发送缓冲区
 * @param   uart_instance 串口实例指针
 */
void Uart_Txbuf_Clear(Uart_Instance_t *uart_instance)
{
  Ring_Buffer_Clear(&uart_instance->tx_buffer_instance);
}

/**
 * @brief   获取发送缓冲区剩余空间
 * @param   uart_instance 串口实例指针
 * @return  剩余空间字节数
 */
uint16_t Uart_GetTxSpace(Uart_Instance_t *uart_instance)
{
  return Ring_Buffer_Space(&uart_instance->tx_buffer_instance);
}

/**
 * @brief   HAL库接收完成回调函数
 * @param   huart HAL串口句柄指针
 */
void HAL_UART_RxCpltCallback(UART_HandleTypeDef *huart)
{
  if (huart == Uart_Debug.huart)
  {
    Ring_Buffer_Put(&Uart_Debug.rx_buffer_instance, Uart_Debug.rx_data);
    HAL_UART_Receive_IT(Uart_Debug.huart, &Uart_Debug.rx_data, 1);
  }
  else if (huart == Uart_HMI.huart)
  {
    Ring_Buffer_Put(&Uart_HMI.rx_buffer_instance, Uart_HMI.rx_data);
    HAL_UART_Receive_IT(Uart_HMI.huart, &Uart_HMI.rx_data, 1);
  }
}

/**
 * @brief   HAL库发送完成回调函数
 * @param   huart HAL串口句柄指针
 */
void HAL_UART_TxCpltCallback(UART_HandleTypeDef *huart)
{
  if (huart == Uart_Debug.huart)
  {
    Uart_TxCpltCallback(&Uart_Debug);
  }
  else if (huart == Uart_HMI.huart)
  {
    Uart_TxCpltCallback(&Uart_HMI);
  }
}

// 错误回调函数
void HAL_UART_ErrorCallback(UART_HandleTypeDef *huart)
{
  // 1. 清除所有错误标志（必须！）
  __HAL_UART_CLEAR_FLAG(huart, UART_FLAG_ORE | UART_FLAG_NE | UART_FLAG_FE | UART_FLAG_PE);

  // 2. 丢弃可能存在的垃圾数据
  // while (__HAL_UART_GET_FLAG(huart, UART_FLAG_RXNE))
  // {
  //   (void)huart->Instance->DR; // 读DR寄存器清除RXNE标志
  // }

  // 3. 只重启发生错误的那个串口
  if (huart->Instance == Uart_Debug.huart->Instance)
  {
    HAL_UART_Receive_IT(Uart_Debug.huart, &Uart_Debug.rx_data, 1);
  }
  else if (huart->Instance == Uart_HMI.huart->Instance)
  {
    HAL_UART_Receive_IT(Uart_HMI.huart, &Uart_HMI.rx_data, 1);
  }
}
