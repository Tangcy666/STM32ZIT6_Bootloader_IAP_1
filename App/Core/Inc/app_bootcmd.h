/**
 * @file    app_bootcmd.h
 * @brief   App 侧监听"进入 Bootloader"命令
 * @note    App 运行期间收到 CMD_ENTER_BOOT(0x40) 帧后，在固定 RAM 位置写入魔数并软复位；
 *          BL 启动时读取该位置，命中则跳过跳转、直接驻留升级模式。
 */
#ifndef APP_BOOTCMD_H
#define APP_BOOTCMD_H

#include <stdint.h>

/* 与 BL 共用：软复位后 SRAM 内容保留，故用固定地址传递请求 */
#define BOOT_REQ_ADDR       0x2001FFF0U
#define BOOT_REQ_MAGIC      0xB00710ADU
#define CMD_ENTER_BOOT      0x40U

void AppBootCmd_Feed(const uint8_t *data, uint32_t len);

#endif /* APP_BOOTCMD_H */
