/**
 * @file    iap_crc.c
 * @brief   CRC16-CCITT-FALSE 与 CRC32 实现
 */
#include "iap_crc.h"

uint16_t Iap_Crc16Update(uint16_t crc, const uint8_t *data, uint32_t len)
{
    uint32_t i;
    uint8_t  bit;

    for (i = 0U; i < len; i++)
    {
        crc ^= (uint16_t)((uint16_t)data[i] << 8);
        for (bit = 0U; bit < 8U; bit++)
        {
            if ((crc & 0x8000U) != 0U)
            {
                crc = (uint16_t)((uint16_t)(crc << 1) ^ 0x1021U);
            }
            else
            {
                crc = (uint16_t)(crc << 1);
            }
        }
    }
    return crc;
}

uint16_t Iap_Crc16(const uint8_t *data, uint32_t len)
{
    return Iap_Crc16Update(0xFFFFU, data, len);
}

uint32_t Iap_Crc32Update(uint32_t crc, const uint8_t *data, uint32_t len)
{
    uint32_t i;
    uint8_t  bit;

    for (i = 0U; i < len; i++)
    {
        crc ^= (uint32_t)data[i];
        for (bit = 0U; bit < 8U; bit++)
        {
            if ((crc & 1U) != 0U)
            {
                crc = (crc >> 1) ^ 0xEDB88320U;
            }
            else
            {
                crc >>= 1;
            }
        }
    }
    return crc;
}

uint32_t Iap_Crc32(const uint8_t *data, uint32_t len)
{
    return Iap_Crc32Update(0xFFFFFFFFU, data, len) ^ 0xFFFFFFFFU;
}
