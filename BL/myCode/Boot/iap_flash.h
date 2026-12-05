/**
 * @file    iap_flash.h
 * @brief   内部 Flash 擦写封装（单槽方案：Boot 占扇区 0，其余 15 扇区给 App）
 * @note    H743 的 HAL 扇区号是"每 Bank 内部 0..7"，Bank 由 Banks 字段选择；
 *          FlashWord 固定 32 B，地址与长度必须 32 B 对齐。
 */
#ifndef IAP_FLASH_H
#define IAP_FLASH_H

#include <stdbool.h>
#include <stdint.h>

#define IAP_APP_BASE            0x08020000U                 /* App 链接基址 */
#define IAP_FLASH_SECTOR_SIZE   0x00020000U                 /* 128 KB */
#define IAP_APP_MAX_SECTORS     15U                         /* 扇区 1..7 + Bank2 0..7 */
#define IAP_APP_MAX_SIZE        (IAP_APP_MAX_SECTORS * IAP_FLASH_SECTOR_SIZE)

/* 按镜像长度计算需要擦除的扇区数：1..15 */
uint32_t Iap_Flash_SectorsForLen(uint32_t len);

/* 逐扇区擦除；first_global: 0..14（0..6 → Bank1 扇区 1..7，7..14 → Bank2 扇区 0..7） */
bool Iap_Flash_EraseSectors(uint32_t first_global, uint32_t count);

/* 32 B 对齐写入，len 必须是 32 的整数倍 */
bool Iap_Flash_Write(uint32_t addr, const uint8_t *data, uint32_t len);

#endif /* IAP_FLASH_H */
