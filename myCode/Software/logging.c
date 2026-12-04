/**
 * @file    logging.c
 * @brief   日志系统模块实现
 */

#include "logging.h"

log_level_t g_current_log_level = LOG_LEVEL_TRACE;

/**
 * @brief   日志系统初始化
 */
void Logging_Init(void)
{
    g_current_log_level = LOG_LEVEL_TRACE;
}

/**
 * @brief   设置日志级别
 * @param   level 日志级别
 */
void Logging_Set_Level(log_level_t level)
{
    g_current_log_level = level;
}

/**
 * @brief   获取当前日志级别
 * @return  当前日志级别
 */
log_level_t Logging_Get_Level(void)
{
    return g_current_log_level;
}

/**
 * @brief   主要的日志打印函数
 * @param   level  日志级别
 * @param   format 格式化字符串
 * @param   ...    可变参数
 */
void vLoggingPrint(log_level_t level, const char *format, ...)
{
    if (level > g_current_log_level)
    {
        return;
    }

    log_message_t log_msg;
    log_msg.level = level;
    log_msg.timestamp = HAL_GetTick();

    va_list args;
    va_start(args, format);
    vsnprintf(log_msg.message, sizeof(log_msg.message), format, args);
    va_end(args);

    log_msg.message[sizeof(log_msg.message) - 1] = '\0';

    const char *level_str;
    switch (log_msg.level)
    {
    case LOG_LEVEL_ERROR:
        level_str = "ERROR";
        break;
    case LOG_LEVEL_WARN:
        level_str = "WARN";
        break;
    case LOG_LEVEL_INFO:
        level_str = "INFO";
        break;
    case LOG_LEVEL_DEBUG:
        level_str = "DEBUG";
        break;
    case LOG_LEVEL_TRACE:
        level_str = "TRACE";
        break;
    default:
        level_str = "UNKNOWN";
        break;
    }

    char formatted_message[LOG_MESSAGE_MAX_LENGTH + 50];
    snprintf(formatted_message, sizeof(formatted_message),
             "[%8lu] [%s] %s\r\n",
             (unsigned long)log_msg.timestamp, level_str, log_msg.message);

    Uart_Send_String_To_Buffer(&Uart_Debug, formatted_message);
}

/**
 * @brief   简单打印函数
 * @param   format 格式化字符串
 * @param   ...    可变参数
 */
void Print(const char *format, ...)
{
    char message[LOG_MESSAGE_MAX_LENGTH];
    va_list args;
    va_start(args, format);
    vsnprintf(message, sizeof(message), format, args);
    va_end(args);

    Uart_Send_String(&Uart_Debug, message);
}
