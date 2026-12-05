/**
 * @file    iap_image.h
 * @brief   App 镜像头（兼作"有效"标志）
 * @note    头固定放在 APP_BASE + 0x400，占 32 B（一个 FlashWord），
 *          必须在整包校验通过后最后写入，写成功即代表镜像可启动。
 *          App 工程必须在该地址预留 32 B 且内容为 0xFF（不能是 0x00，
 *          否则已编程区域无法再写入新头）。
 */
#ifndef IAP_IMAGE_H
#define IAP_IMAGE_H

#include <stdbool.h>
#include <stdint.h>

#define IAP_HDR_OFFSET      0x400U
#define IAP_HDR_ADDR        (IAP_APP_BASE + IAP_HDR_OFFSET)
#define IAP_HDR_MAGIC       0x50414D49U     /* "IMAP"：IAP 下载并校验通过后写入 */
#define IAP_HDR_MAGIC_KEIL  0x4C49454BU     /* "KEIL"：调试器直烧镜像自带，仅做向量表检查 */

typedef struct
{
    uint32_t magic;         /* IAP_HDR_MAGIC */
    uint32_t img_len;       /* 镜像长度（字节，含头区空洞） */
    uint32_t img_crc32;     /* 整包 CRC32（头 32 B 按 0xFF 参与） */
    uint32_t version;       /* 固件版本 */
    uint32_t hdr_crc;       /* 前 16 B 的 CRC32 */
    uint32_t reserved[3];   /* 0xFFFFFFFF */
} Iap_ImageHeader_t;        /* 32 B */

/* 头是否有效（magic + hdr_crc + 长度与向量表合法性） */
bool Iap_Image_IsValid(void);

/* 读取头中的镜像长度；无效时返回 0 */
uint32_t Iap_Image_Length(void);

/* 回读整个镜像计算 CRC32 并与期望值比对（头区按 0xFF 参与） */
bool Iap_Image_Verify(uint32_t len, uint32_t expect_crc);

/* 写入镜像头（最后一步），返回是否成功 */
bool Iap_Image_WriteHeader(uint32_t len, uint32_t crc, uint32_t version);

#endif /* IAP_IMAGE_H */
