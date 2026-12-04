/**
 * @file    logging.h
 * @brief   日志系统模块
 */

#ifndef LOGGING_H
#define LOGGING_H

#include "uart.h"
#include <stdint.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdarg.h>



/**
 * @brief 日志级别定义
 */
typedef enum
{
    LOG_LEVEL_ERROR = 0,
    LOG_LEVEL_WARN = 1,
    LOG_LEVEL_INFO = 2,
    LOG_LEVEL_DEBUG = 3,
    LOG_LEVEL_TRACE = 4
} log_level_t;

/**
 * @brief 日志配置
 */
#define LOG_QUEUE_SIZE 32
#define LOG_MESSAGE_MAX_LENGTH 256

/**
 * @brief 日志消息结构
 */
typedef struct
{
    log_level_t level;
    char message[LOG_MESSAGE_MAX_LENGTH];
    uint32_t timestamp;
} log_message_t;

/**
 * @brief 全局变量声明
 */
extern log_level_t g_current_log_level;

/**
 * @brief 函数声明
 */
void Logging_Init(void);
void vLoggingPrint(log_level_t level, const char *format, ...);
void Print(const char *format, ...);
void Logging_Set_Level(log_level_t level);
log_level_t Logging_Get_Level(void);

/**
 * @brief 便捷宏定义
 */
#define LOG_ERROR(format, ...) vLoggingPrint(LOG_LEVEL_ERROR, format, ##__VA_ARGS__)
#define LOG_WARN(format, ...) vLoggingPrint(LOG_LEVEL_WARN, format, ##__VA_ARGS__)
#define LOG_INFO(format, ...) vLoggingPrint(LOG_LEVEL_INFO, format, ##__VA_ARGS__)
#define LOG_DEBUG(format, ...) vLoggingPrint(LOG_LEVEL_DEBUG, format, ##__VA_ARGS__)
#define LOG_TRACE(format, ...) vLoggingPrint(LOG_LEVEL_TRACE, format, ##__VA_ARGS__)

#endif
