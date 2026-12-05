/**
 * @file    iap_flash.c
 * @brief   内部 Flash 擦除 / 编程封装
 */
#include "iap_flash.h"
#include "boot_wdg.h"
#include "main.h"
#include <string.h>

uint32_t Iap_Flash_SectorsForLen(uint32_t len)
{
    uint32_t n;

    if (len == 0U)
    {
        return 1U;
    }
    n = (len + IAP_FLASH_SECTOR_SIZE - 1U) / IAP_FLASH_SECTOR_SIZE;
    if (n > IAP_APP_MAX_SECTORS)
    {
        n = IAP_APP_MAX_SECTORS;
    }
    return n;
}

/* 全局扇区号 → (Bank, Bank 内部扇区号) */
static uint32_t bank_of(uint32_t global, uint32_t *sector)
{
    if (global < 7U)
    {
        *sector = global + 1U;      /* Bank1 扇区 1..7 给 App */
        return FLASH_BANK_1;
    }
    *sector = global - 7U;          /* Bank2 扇区 0..7 */
    return FLASH_BANK_2;
}

bool Iap_Flash_EraseSectors(uint32_t first_global, uint32_t count)
{
    uint32_t i;
    bool ok = true;

    if ((count == 0U) || ((first_global + count) > IAP_APP_MAX_SECTORS))
    {
        return false;
    }

    HAL_FLASH_Unlock();
    __HAL_FLASH_CLEAR_FLAG(FLASH_FLAG_ALL_ERRORS_BANK1 | FLASH_FLAG_ALL_ERRORS_BANK2);

    for (i = 0U; i < count; i++)
    {
        FLASH_EraseInitTypeDef erase = {0};
        uint32_t sector_error = 0U;
        uint32_t sector = 0U;
        uint32_t bank = bank_of(first_global + i, &sector);

        erase.TypeErase    = FLASH_TYPEERASE_SECTORS;
        erase.Banks        = bank;
        erase.Sector       = sector;
        erase.NbSectors    = 1U;
        erase.VoltageRange = FLASH_VOLTAGE_RANGE_3;     /* 2.7–3.6 V，并行度最高 */

        if (HAL_FLASHEx_Erase(&erase, &sector_error) != HAL_OK)
        {
            ok = false;
            break;
        }
        Boot_Wdg_Feed();        /* 单扇区擦除约 1 s，逐扇区喂狗 */
    }

    HAL_FLASH_Lock();
    SCB_InvalidateICache();
    return ok;
}

bool Iap_Flash_Write(uint32_t addr, const uint8_t *data, uint32_t len)
{
    uint32_t i;
    bool ok = true;

    if ((data == NULL) || (len == 0U) || ((len % 32U) != 0U) || ((addr % 32U) != 0U))
    {
        return false;
    }

    HAL_FLASH_Unlock();
    __HAL_FLASH_CLEAR_FLAG(FLASH_FLAG_ALL_ERRORS_BANK1 | FLASH_FLAG_ALL_ERRORS_BANK2);

    for (i = 0U; i < len; i += 32U)
    {
        if ((i % 8192U) == 0U)
        {
            Boot_Wdg_Feed();    /* 每 8 KB 喂一次，128 KB 整块约 410 ms */
        }
        /* 源缓冲若由 DMA 写入，必须先回写 D-Cache；此处保留防御性调用 */
        SCB_CleanDCache_by_Addr((void *)(data + i), 32);

        if (HAL_FLASH_Program(FLASH_TYPEPROGRAM_FLASHWORD, addr + i,
                              (uint32_t)(uintptr_t)(data + i)) != HAL_OK)
        {
            ok = false;
            break;
        }
    }

    HAL_FLASH_Lock();
    SCB_InvalidateICache();
    return ok;
}
