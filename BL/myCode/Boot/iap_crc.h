/**
 * @file    iap_crc.h
 * @brief   CRC16-CCITT / CRC32 计算（逐位实现，Flash 回读校验足够快）
 */
#ifndef IAP_CRC_H
#define IAP_CRC_H

#include <stdint.h>

/* CRC16-CCITT-FALSE，初值 0xFFFF */
uint16_t Iap_Crc16Update(uint16_t crc, const uint8_t *data, uint32_t len);
uint16_t Iap_Crc16(const uint8_t *data, uint32_t len);

/* CRC32 (IEEE 802.3)，update 的 crc 初值传 0xFFFFFFFFU */
uint32_t Iap_Crc32Update(uint32_t crc, const uint8_t *data, uint32_t len);
uint32_t Iap_Crc32(const uint8_t *data, uint32_t len);

#endif /* IAP_CRC_H */
