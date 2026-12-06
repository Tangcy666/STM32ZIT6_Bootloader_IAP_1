/**
 * @file    iap_app_port.h
 * @brief   App 接入 STM32H743 IAP Bootloader 的对外接口
 *
 * 只需把 iap_app_port.c 与 iap_app_port.h 加入工程，并在串口收包路径调用
 * AppBootCmd_Feed()，再把 IROM 起始地址改为 0x08020000、大小改为 0x1E0000。
 */
#ifndef IAP_APP_PORT_H
#define IAP_APP_PORT_H

#include <stdint.h>

/* ---------------------------------------------------------------------------
 * 与 Bootloader 共用的约定，改动须与 BL 及上位机同步
 * ------------------------------------------------------------------------- */
#define BOOT_REQ_ADDR       0x2001FFF0U     /* DTCM 顶部 4 B，不经 Cache */
#define BOOT_REQ_MAGIC      0xB00710ADU     /* 请求魔数 */
#define CMD_ENTER_BOOT      0x40U           /* 进入升级模式命令字 */

/**
 * @brief  投喂串口收到的原始字节，识别"进入升级模式"命令
 * @param  data  本次新收到的字节（不是缓冲区全量）
 * @param  len   字节数，可为 0
 *
 * 最小帧长 9 字节。ENTER_BOOT 帧不带负载，LEN 必须为 0，故整帧固定：
 *
 *   AA 55    帧头                    2 字节
 *   SEQ      序号（小端）            2 字节
 *   CMD      命令字 0x40             1 字节
 *   LEN      负载长度，必须为 0       2 字节
 *   CRC16    CCITT-FALSE，覆盖 SEQ..LEN 共 5 字节   2 字节
 *                                   -----------
 *                                   合计 9 字节
 *
 *   实例：AA 55 00 00 40 00 00 A1 0C
 *
 * 解析状态跨调用保持，因此：
 *   - 可一次投喂整帧，也可逐字节投喂或任意分块，调用方不必自己拼帧；
 *   - 触发发生在累计收到第 9 字节时，单次调用不要求 len >= 9；
 *   - 同一批字节不可重复投喂，否则帧头会与后续字节错位。
 *     若每次都传入缓冲区全量而非本次新增部分，即属此错误。
 *
 * 命中 CMD_ENTER_BOOT(0x40) 时写入 BOOT_REQ_ADDR 并软复位，不返回；
 * 未命中时立即返回，可在主循环中逐帧调用。
 */
void AppBootCmd_Feed(const uint8_t *data, uint32_t len);

/**
 * @brief  校验数据开头是否为"进入升级模式"帧（无状态，O(1)）
 * @param  buf  缓冲区首地址
 * @param  len  缓冲区有效字节数；**必须显式给出，不可用 strlen() 求**
 *
 * 适用于接收侧按整帧交付、IAP 命令固定位于数据开头的场合。
 * 只比较前 9 字节，不做全文搜索，也不保存任何状态。
 *
 * 与 AppBootCmd_Feed() 的区别：
 *
 *   AppBootCmd_Feed()   有状态，按增量投喂，适合取出即消费的环形缓冲；
 *   AppBootCmd_Check()  无状态，只看开头一帧，适合整块传入且命令在头部。
 *
 * 因为无状态，重复调用结果一致，不会因重复投喂而错位。
 * 若数据不足 9 字节或开头不是该帧，正常返回；命中则写入 BOOT_REQ_ADDR
 * 并软复位，不返回。
 *
 * 帧布局（最小帧长 9 字节）：
 *
 *   AA 55    帧头                                      2 字节
 *   SEQ      序号（小端）                              2 字节
 *   CMD      命令字 0x40                               1 字节
 *   LEN      负载长度，必须为 0                         2 字节
 *   CRC16    CCITT-FALSE，覆盖 SEQ..LEN 共 5 字节       2 字节
 *                                                     ---------
 *                                                     合计 9 字节
 *
 * @note   若帧并不在数据开头（例如你的协议还有自己的头部），
 *         请把 buf 指向该帧的起始位置再调用。
 *
 * @warning 帧内第 3、4、6、7 字节为 0x00（SEQ 与 LEN 均为 0），
 *          因此**不可**对缓冲区使用 strlen()：它会在第 2 字节处截断，
 *          实际只传入 2 字节，永远无法命中。必须另行记录长度。
 */
void AppBootCmd_Check(const uint8_t *buf, uint32_t len);

#endif /* IAP_APP_PORT_H */
