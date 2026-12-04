/**
 * @file    ring_buffer.h
 * @brief   环形缓冲区模块
 * @details 实现一个支持覆盖写入的环形缓冲区，当缓冲区满时新数据会覆盖最旧的数据
 */

#ifndef RING_BUFFER_H
#define RING_BUFFER_H

#include <stdint.h>
#include <stdbool.h>
#include <string.h>

/**
 * @brief 环形缓冲区结构体
 */
typedef struct
{
    uint8_t *buffer;        // 缓冲区指针
    uint16_t size;          // 缓冲区大小
    volatile uint16_t head; // 写入位置
    volatile uint16_t tail; // 读取位置
} Ring_Buffer_Instance_t;

/**
 * @brief   初始化环形缓冲区
 * @param   rb     环形缓冲区结构体指针
 * @param   buffer 缓冲区内存
 * @param   size   缓冲区大小
 */
void Ring_Buffer_Init(Ring_Buffer_Instance_t *rb, uint8_t *buffer, uint16_t size);

/**
 * @brief   检查缓冲区是否为空
 * @param   rb 环形缓冲区结构体指针
 * @return  true: 缓冲区为空, false: 缓冲区不为空
 */
bool Ring_Buffer_Is_Empty(const Ring_Buffer_Instance_t *rb);

/**
 * @brief   检查缓冲区是否已满
 * @param   rb 环形缓冲区结构体指针
 * @return  true: 缓冲区已满, false: 缓冲区未满
 */
bool Ring_Buffer_Is_Full(const Ring_Buffer_Instance_t *rb);

/**
 * @brief   获取缓冲区中数据数量
 * @param   rb 环形缓冲区结构体指针
 * @return  缓冲区中数据数量
 */
uint16_t Ring_Buffer_Count(const Ring_Buffer_Instance_t *rb);

/**
 * @brief   获取缓冲区剩余空间
 * @param   rb 环形缓冲区结构体指针
 * @return  剩余空间字节数
 */
uint16_t Ring_Buffer_Space(const Ring_Buffer_Instance_t *rb);

/**
 * @brief   向缓冲区写入一个字节（覆盖模式）
 * @param   rb   环形缓冲区结构体指针
 * @param   data 要写入的数据
 * @return  true: 写入成功, false: 写入失败
 * @note    当缓冲区满时，新数据会覆盖最旧的数据
 */
bool Ring_Buffer_Put(Ring_Buffer_Instance_t *rb, uint8_t data);

/**
 * @brief   从缓冲区读取一个字节
 * @param   rb   环形缓冲区结构体指针
 * @param   data 数据存储指针
 * @return  true: 读取成功, false: 读取失败
 */
bool Ring_Buffer_Get(Ring_Buffer_Instance_t *rb, uint8_t *data);

/**
 * @brief   向缓冲区写入多个字节（覆盖模式）
 * @param   rb     环形缓冲区结构体指针
 * @param   data   数据指针
 * @param   length 数据长度
 * @return  实际写入的数据长度
 * @note    当缓冲区空间不足时，新数据会覆盖最旧的数据
 */
uint16_t Ring_Buffer_Put_Multiple(Ring_Buffer_Instance_t *rb, const uint8_t *data, uint16_t length);

/**
 * @brief   从缓冲区读取多个字节
 * @param   rb         环形缓冲区结构体指针
 * @param   data       数据存储指针
 * @param   max_length 最大读取长度
 * @return  实际读取的数据长度
 */
uint16_t Ring_Buffer_Get_Multiple(Ring_Buffer_Instance_t *rb, uint8_t *data, uint16_t max_length);

/**
 * @brief   查看缓冲区数据但不删除
 * @param   rb     环形缓冲区结构体指针
 * @param   data   数据存储指针
 * @param   offset 偏移量
 * @return  true: 成功, false: 失败
 */
bool Ring_Buffer_Peek(const Ring_Buffer_Instance_t *rb, uint8_t *data, uint16_t offset);

/**
 * @brief   丢弃缓冲区中的数据
 * @param   rb     环形缓冲区结构体指针
 * @param   length 要丢弃的数据长度
 * @return  实际丢弃的数据长度
 */
uint16_t Ring_Buffer_Discard(Ring_Buffer_Instance_t *rb, uint16_t length);

/**
 * @brief   清空缓冲区
 * @param   rb 环形缓冲区结构体指针
 */
void Ring_Buffer_Clear(Ring_Buffer_Instance_t *rb);

#endif
