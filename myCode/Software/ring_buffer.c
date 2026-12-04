/**
 * @file    ring_buffer.c
 * @brief   环形缓冲区模块实现
 */

#include "ring_buffer.h"

/**
 * @brief   初始化环形缓冲区
 * @param   rb     环形缓冲区结构体指针
 * @param   buffer 缓冲区内存
 * @param   size   缓冲区大小
 */
void Ring_Buffer_Init(Ring_Buffer_Instance_t *rb, uint8_t *buffer, uint16_t size)
{
    if (rb == NULL || buffer == NULL || size == 0)
        return;

    rb->buffer = buffer;
    rb->size = size;
    rb->head = 0;
    rb->tail = 0;
}

/**
 * @brief   检查缓冲区是否为空
 * @param   rb 环形缓冲区结构体指针
 * @return  true: 缓冲区为空, false: 缓冲区不为空
 */
bool Ring_Buffer_Is_Empty(const Ring_Buffer_Instance_t *rb)
{
    if (rb == NULL)
        return true;

    return (rb->head == rb->tail);
}

/**
 * @brief   检查缓冲区是否已满
 * @param   rb 环形缓冲区结构体指针
 * @return  true: 缓冲区已满, false: 缓冲区未满
 */
bool Ring_Buffer_Is_Full(const Ring_Buffer_Instance_t *rb)
{
    if (rb == NULL)
        return true;

    return ((rb->head + 1) % rb->size == rb->tail);
}

/**
 * @brief   获取缓冲区中数据数量
 * @param   rb 环形缓冲区结构体指针
 * @return  缓冲区中数据数量
 * @note    通过 head 和 tail 指针直接计算，不使用 count 计数
 */
uint16_t Ring_Buffer_Count(const Ring_Buffer_Instance_t *rb)
{
    if (rb == NULL)
        return 0;

    if (rb->head >= rb->tail)
    {
        return rb->head - rb->tail;
    }
    else
    {
        return rb->size - rb->tail + rb->head;
    }
}

/**
 * @brief   获取缓冲区剩余空间
 * @param   rb 环形缓冲区结构体指针
 * @return  剩余空间字节数
 */
uint16_t Ring_Buffer_Space(const Ring_Buffer_Instance_t *rb)
{
    if (rb == NULL)
        return 0;

    return rb->size - Ring_Buffer_Count(rb) - 1;
}

/**
 * @brief   向缓冲区写入一个字节（覆盖模式）
 * @param   rb   环形缓冲区结构体指针
 * @param   data 要写入的数据
 * @return  true: 写入成功, false: 写入失败
 * @note    当缓冲区满时，新数据会覆盖最旧的数据
 */
bool Ring_Buffer_Put(Ring_Buffer_Instance_t *rb, uint8_t data)
{
    if (rb == NULL)
        return false;

    rb->buffer[rb->head] = data;
    rb->head = (rb->head + 1) % rb->size;

    if (rb->head == rb->tail)
    {
        rb->tail = (rb->tail + 1) % rb->size;
    }

    return true;
}

/**
 * @brief   从缓冲区读取一个字节
 * @param   rb   环形缓冲区结构体指针
 * @param   data 数据存储指针
 * @return  true: 读取成功, false: 读取失败
 */
bool Ring_Buffer_Get(Ring_Buffer_Instance_t *rb, uint8_t *data)
{
    if (rb == NULL || data == NULL || Ring_Buffer_Is_Empty(rb))
        return false;

    *data = rb->buffer[rb->tail];
    rb->tail = (rb->tail + 1) % rb->size;

    return true;
}

/**
 * @brief   向缓冲区写入多个字节（覆盖模式）
 * @param   rb     环形缓冲区结构体指针
 * @param   data   数据指针
 * @param   length 数据长度
 * @return  实际写入的数据长度
 * @note    当缓冲区空间不足时，新数据会覆盖最旧的数据
 */
uint16_t Ring_Buffer_Put_Multiple(Ring_Buffer_Instance_t *rb, const uint8_t *data, uint16_t length)
{
    if (rb == NULL || data == NULL || length == 0)
        return 0;

    for (uint16_t i = 0; i < length; i++)
    {
        Ring_Buffer_Put(rb, data[i]);
    }

    return length;
}

/**
 * @brief   从缓冲区读取多个字节
 * @param   rb         环形缓冲区结构体指针
 * @param   data       数据存储指针
 * @param   max_length 最大读取长度
 * @return  实际读取的数据长度
 */
uint16_t Ring_Buffer_Get_Multiple(Ring_Buffer_Instance_t *rb, uint8_t *data, uint16_t max_length)
{
    if (rb == NULL || data == NULL || max_length == 0)
        return 0;

    uint16_t available_data = Ring_Buffer_Count(rb);
    uint16_t read_length = (max_length > available_data) ? available_data : max_length;

    for (uint16_t i = 0; i < read_length; i++)
    {
        Ring_Buffer_Get(rb, &data[i]);
    }

    return read_length;
}

/**
 * @brief   查看缓冲区数据但不删除
 * @param   rb     环形缓冲区结构体指针
 * @param   data   数据存储指针
 * @param   offset 偏移量
 * @return  true: 成功, false: 失败
 */
bool Ring_Buffer_Peek(const Ring_Buffer_Instance_t *rb, uint8_t *data, uint16_t offset)
{
    if (rb == NULL || data == NULL || offset >= Ring_Buffer_Count(rb))
        return false;

    uint16_t index = (rb->tail + offset) % rb->size;
    *data = rb->buffer[index];

    return true;
}

/**
 * @brief   丢弃缓冲区中的数据
 * @param   rb     环形缓冲区结构体指针
 * @param   length 要丢弃的数据长度
 * @return  实际丢弃的数据长度
 */
uint16_t Ring_Buffer_Discard(Ring_Buffer_Instance_t *rb, uint16_t length)
{
    if (rb == NULL || length == 0)
        return 0;

    uint16_t available_data = Ring_Buffer_Count(rb);
    uint16_t discard_length = (length > available_data) ? available_data : length;

    rb->tail = (rb->tail + discard_length) % rb->size;

    return discard_length;
}

/**
 * @brief   清空缓冲区
 * @param   rb 环形缓冲区结构体指针
 */
void Ring_Buffer_Clear(Ring_Buffer_Instance_t *rb)
{
    if (rb == NULL)
        return;

    rb->head = 0;
    rb->tail = 0;
}
