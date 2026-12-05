/**
 * @file    iap_image.c
 * @brief   镜像头读写与整包校验
 */
#include "iap_image.h"
#include "iap_crc.h"
#include "iap_flash.h"
#include "main.h"
#include <string.h>

static const uint8_t s_ff32[32] =
{
    0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF
};

static void read_header(Iap_ImageHeader_t *hdr)
{
    memcpy(hdr, (const void *)IAP_HDR_ADDR, sizeof(Iap_ImageHeader_t));
}

bool Iap_Image_IsValid(void)
{
    Iap_ImageHeader_t hdr;
    uint32_t sp;
    uint32_t rv;

    read_header(&hdr);

    if (hdr.magic == IAP_HDR_MAGIC)
    {
        /* IAP 安装：长度 / 头校验都必须成立 */
        if (hdr.hdr_crc != Iap_Crc32((const uint8_t *)&hdr, 16U))
        {
            return false;
        }
        if ((hdr.img_len == 0U) || (hdr.img_len > IAP_APP_MAX_SIZE))
        {
            return false;
        }
    }
    else if (hdr.magic != IAP_HDR_MAGIC_KEIL)
    {
        /* 既不是 IAP 头也不是直烧标记：无有效镜像 */
        return false;
    }
    /* 注意：KEIL 直烧镜像没有长度与 CRC 信息，仅靠向量表判据放行 */

    /* 向量表合法性：栈顶在 RAM，复位向量在 App 区且 Thumb 位为 1 */
    sp = *(volatile uint32_t *)IAP_APP_BASE;
    rv = *(volatile uint32_t *)(IAP_APP_BASE + 4U);
    if ((sp < 0x20000000U) || (sp > 0x24080000U))
    {
        return false;
    }
    if ((rv < IAP_APP_BASE) || (rv >= (IAP_APP_BASE + IAP_APP_MAX_SIZE)))
    {
        return false;
    }
    if ((rv & 1U) == 0U)
    {
        return false;
    }
    return true;
}

uint32_t Iap_Image_Length(void)
{
    Iap_ImageHeader_t hdr;

    read_header(&hdr);
    return (hdr.magic == IAP_HDR_MAGIC) ? hdr.img_len : 0U;
}

bool Iap_Image_Verify(uint32_t len, uint32_t expect_crc)
{
    const uint8_t *base = (const uint8_t *)IAP_APP_BASE;
    uint32_t crc = 0xFFFFFFFFU;

    if ((len == 0U) || (len > IAP_APP_MAX_SIZE))
    {
        return false;
    }

    /* 编程后读回，先失效 D-Cache，避免读到缓存中的旧 0xFF */
    SCB_InvalidateDCache_by_Addr((void *)IAP_APP_BASE, (int32_t)len);

    if (len <= (IAP_HDR_OFFSET + 32U))
    {
        crc = Iap_Crc32Update(crc, base, len);
    }
    else
    {
        crc = Iap_Crc32Update(crc, base, IAP_HDR_OFFSET);
        crc = Iap_Crc32Update(crc, s_ff32, 32U);                       /* 头区按 0xFF 参与 */
        crc = Iap_Crc32Update(crc, base + IAP_HDR_OFFSET + 32U,
                              len - IAP_HDR_OFFSET - 32U);
    }
    crc ^= 0xFFFFFFFFU;

    return (crc == expect_crc);
}

bool Iap_Image_WriteHeader(uint32_t len, uint32_t crc, uint32_t version)
{
    Iap_ImageHeader_t hdr;

    memset(&hdr, 0xFF, sizeof(hdr));
    hdr.magic    = IAP_HDR_MAGIC;
    hdr.img_len  = len;
    hdr.img_crc32 = crc;
    hdr.version  = version;
    hdr.hdr_crc  = Iap_Crc32((const uint8_t *)&hdr, 16U);

    return Iap_Flash_Write(IAP_HDR_ADDR, (const uint8_t *)&hdr, sizeof(hdr));
}
