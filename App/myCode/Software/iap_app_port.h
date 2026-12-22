/**
 * @file    iap_app_port.h
 * @brief   App 接入 STM32H743 IAP Bootloader 的对外接口
 *
 * 只需把 iap_app_port.c 与 iap_app_port.h 加入工程，并在串口收包路径调用
 * AppBootCmd_Feed()（或整帧方式调用 AppBootCmd_Check()），
 * 再把 IROM 起始地址改为 0x08020000、大小改为 0x1E0000。
 *
 * App 运行期直接响应以下无负载 IAP 命令：
 *   PING       (0x01) 立即回 4 字节版本 + 标签 "AP"，主机据此确认 App 在线；
 *   REBOOT     (0x30) 回 ACK 后软复位，正常重启回到 App（不进入 Bootloader）；
 *   ENTER_BOOT (0x40) 写请求标志后软复位，驻留 Bootloader。
 * 其他合法帧校验后静默忽略；主机需要 info / read / download 等时仍用
 * --enter 先切入 Bootloader。
 *
 * 应答默认通过工程内的 Uart_Debug 发送（uart.h 的 Uart_Send_Data）；
 * 移植到其它工程时，只需修改 iap_app_port.c 中的 app_tx() 一个函数。
 */
#ifndef IAP_APP_PORT_H
#define IAP_APP_PORT_H

#include <stdint.h>

/* ---------------------------------------------------------------------------
 * 与 Bootloader 及上位机共用的约定，改动须同步 BL 与 tools 下两个客户端
 * ------------------------------------------------------------------------- */
#define BOOT_REQ_ADDR       0x2001FFF0U     /* DTCM 顶部 4 B，不经 Cache */
#define BOOT_REQ_MAGIC      0xB00710ADU     /* 请求魔数 */
#define CMD_PING            0x01U           /* 探测：立即应答 */
#define CMD_REBOOT          0x30U           /* 重启：回 ACK 后软复位，回到 App */
#define CMD_ENTER_BOOT      0x40U           /* 进入升级模式 */
#define APP_PORT_VERSION    0x0100U         /* PING 应答 version 字段，格式同 BL */
#define APP_PORT_TAG        "AP"            /* PING 应答标签，区别于 BL 的 "BL" */

/**
 * @brief  投喂串口收到的原始字节，解析 IAP 帧并处理支持的命令
 * @param  data  本次新收到的字节（不是缓冲区全量）
 * @param  len   字节数，可为 0
 *
 * 帧格式（与 Bootloader 相同）：
 *
 *   AA 55 | SEQ(2,LE) | CMD(1) | LEN(2,LE) | PAYLOAD(LEN) | CRC16(2,LE)
 *
 *   CRC16-CCITT-FALSE（多项式 0x1021，初值 0xFFFF），覆盖 SEQ..PAYLOAD。
 *
 * 解析状态跨调用保持，可按任意块大小投喂，调用方不必自己拼帧；
 * 同一批字节不可重复投喂，否则帧头会与后续字节错位。
 *
 * 完整帧且 CRC 正确时的动作：
 *   - CMD_PING(0x01), LEN=0：回 4 字节版本 + "AP"（应答命令字 0x81）；
 *   - CMD_REBOOT(0x30), LEN=0：回空 ACK（0xB0）后软复位，正常重启回 App；
 *   - CMD_ENTER_BOOT(0x40), LEN=0：写 BOOT_REQ_ADDR 后软复位，驻留 Bootloader；
 *   - 其他命令或带负载帧：校验后忽略，不回 NAK，由主机按超时/回显判定。
 *
 * 带负载的帧只流式参与 CRC 计算，不缓存负载（最大接受 2052 B）。
 *
 * @note   应答通过 Uart_Debug 阻塞发送；调用处原有回显与本函数应答会先后到达主机，
 *         上位机已能跳过请求回显并读取随后的应答。
 */
void AppBootCmd_Feed(const uint8_t *data, uint32_t len);

/**
 * @brief  无状态校验数据开头的一帧（O(1)），命中则执行与 Feed 相同的动作
 * @param  buf  缓冲区首地址
 * @param  len  缓冲区有效字节数；**必须显式给出，不可用 strlen() 求**
 *
 * 适用于接收侧按整帧交付、命令固定位于数据开头的场合。
 * 只解析无负载帧（整帧固定 9 字节）：帧头 + CMD + LEN==0 + CRC16。
 * 支持 CMD_PING / CMD_REBOOT / CMD_ENTER_BOOT；其他命令或带负载帧直接返回。
 *
 * 与 AppBootCmd_Feed() 的区别：
 *
 *   AppBootCmd_Feed()   有状态，按增量投喂，适合取出即消费的环形缓冲；
 *   AppBootCmd_Check()  无状态，只看开头一帧，适合整块传入且命令在头部。
 *
 * 因为无状态，重复调用结果一致，不会因重复投喂而错位。
 * 命中 CMD_PING 会发送应答；命中 CMD_REBOOT / CMD_ENTER_BOOT 会软复位，不返回。
 *
 * @note   若帧并不在数据开头（例如你的协议还有自己的头部），
 *         请把 buf 指向该帧的起始位置再调用。
 *
 * @warning 命令帧中 SEQ / LEN 可能含 0x00，**不可**对缓冲区使用 strlen()，
 *          否则会在第一个 0x00 处截断；必须另行记录长度。
 */
void AppBootCmd_Check(const uint8_t *buf, uint32_t len);

#endif /* IAP_APP_PORT_H */
