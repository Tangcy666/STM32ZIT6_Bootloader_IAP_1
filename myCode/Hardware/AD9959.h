#ifndef _AD9959_H_
#define _AD9959_H_
#include "main.h"
#include "stdint.h"

// AD9959 GPIO引脚定义
#define UPDATE_Pin GPIO_PIN_7
#define UPDATE_GPIO_Port GPIOE

#define CS_Pin GPIO_PIN_8
#define CS_GPIO_Port GPIOE

#define SCLK_Pin GPIO_PIN_9
#define SCLK_GPIO_Port GPIOE

#define SDIO0_Pin GPIO_PIN_10
#define SDIO0_GPIO_Port GPIOE

#define Reset_Pin GPIO_PIN_11
#define Reset_GPIO_Port GPIOE

// #define PS0_Pin         GPIO_PIN_8
// #define PS0_GPIO_Port   GPIOE

// #define PS1_Pin         GPIO_PIN_10
// #define PS1_GPIO_Port   GPIOE

// #define PS2_Pin         GPIO_PIN_12
// #define PS2_GPIO_Port   GPIOE

// #define PS3_Pin         GPIO_PIN_14
// #define PS3_GPIO_Port   GPIOE

// #define SDIO1_Pin       GPIO_PIN_4
// #define SDIO1_GPIO_Port GPIOA

// #define SDIO2_Pin       GPIO_PIN_3
// #define SDIO2_GPIO_Port GPIOA

// #define SDIO3_Pin       GPIO_PIN_8
// #define SDIO3_GPIO_Port GPIOA

// #define AD9959_PWR_Pin  GPIO_PIN_9
// #define AD9959_PWR_GPIO_Port GPIOA

// GPIO操作宏定义
#define CS_H() HAL_GPIO_WritePin(CS_GPIO_Port, CS_Pin, GPIO_PIN_SET)
#define CS_L() HAL_GPIO_WritePin(CS_GPIO_Port, CS_Pin, GPIO_PIN_RESET)

#define SCLK_H() HAL_GPIO_WritePin(SCLK_GPIO_Port, SCLK_Pin, GPIO_PIN_SET)
#define SCLK_L() HAL_GPIO_WritePin(SCLK_GPIO_Port, SCLK_Pin, GPIO_PIN_RESET)

#define UPDATE_H() HAL_GPIO_WritePin(UPDATE_GPIO_Port, UPDATE_Pin, GPIO_PIN_SET)
#define UPDATE_L() HAL_GPIO_WritePin(UPDATE_GPIO_Port, UPDATE_Pin, GPIO_PIN_RESET)

// #define PS0_H()         HAL_GPIO_WritePin(PS0_GPIO_Port, PS0_Pin, GPIO_PIN_SET)
// #define PS0_L()         HAL_GPIO_WritePin(PS0_GPIO_Port, PS0_Pin, GPIO_PIN_RESET)

// #define PS1_H()         HAL_GPIO_WritePin(PS1_GPIO_Port, PS1_Pin, GPIO_PIN_SET)
// #define PS1_L()         HAL_GPIO_WritePin(PS1_GPIO_Port, PS1_Pin, GPIO_PIN_RESET)

// #define PS2_H()         HAL_GPIO_WritePin(PS2_GPIO_Port, PS2_Pin, GPIO_PIN_SET)
// #define PS2_L()         HAL_GPIO_WritePin(PS2_GPIO_Port, PS2_Pin, GPIO_PIN_RESET)

// #define PS3_H()         HAL_GPIO_WritePin(PS3_GPIO_Port, PS3_Pin, GPIO_PIN_SET)
// #define PS3_L()         HAL_GPIO_WritePin(PS3_GPIO_Port, PS3_Pin, GPIO_PIN_RESET)

#define SDIO0_H() HAL_GPIO_WritePin(SDIO0_GPIO_Port, SDIO0_Pin, GPIO_PIN_SET)
#define SDIO0_L() HAL_GPIO_WritePin(SDIO0_GPIO_Port, SDIO0_Pin, GPIO_PIN_RESET)

// #define SDIO1_H()       HAL_GPIO_WritePin(SDIO1_GPIO_Port, SDIO1_Pin, GPIO_PIN_SET)
// #define SDIO1_L()       HAL_GPIO_WritePin(SDIO1_GPIO_Port, SDIO1_Pin, GPIO_PIN_RESET)

// #define SDIO2_H()       HAL_GPIO_WritePin(SDIO2_GPIO_Port, SDIO2_Pin, GPIO_PIN_SET)
// #define SDIO2_L()       HAL_GPIO_WritePin(SDIO2_GPIO_Port, SDIO2_Pin, GPIO_PIN_RESET)

// #define SDIO3_H()       HAL_GPIO_WritePin(SDIO3_GPIO_Port, SDIO3_Pin, GPIO_PIN_SET)
// #define SDIO3_L()       HAL_GPIO_WritePin(SDIO3_GPIO_Port, SDIO3_Pin, GPIO_PIN_RESET)

// #define AD9959_PWR_H()  HAL_GPIO_WritePin(AD9959_PWR_GPIO_Port, AD9959_PWR_Pin, GPIO_PIN_SET)
// #define AD9959_PWR_L()  HAL_GPIO_WritePin(AD9959_PWR_GPIO_Port, AD9959_PWR_Pin, GPIO_PIN_RESET)

#define Reset_H() HAL_GPIO_WritePin(Reset_GPIO_Port, Reset_Pin, GPIO_PIN_SET)
#define Reset_L() HAL_GPIO_WritePin(Reset_GPIO_Port, Reset_Pin, GPIO_PIN_RESET)

// AD9959寄存器地址定义
#define CSR_ADD 0x00 // CSR 通道选择寄存器
#define FR1_ADD 0x01 // FR1 功能寄存器1
#define FR2_ADD 0x02 // FR2 功能寄存器2
#define CFR_ADD 0x03 // CFR 通道功能寄存器

#define CFTW0_ADD 0x04 // CTW0 通道频率转换字寄存器
#define CPOW0_ADD 0x05 // CPW0 通道相位转换字寄存器
#define ACR_ADD 0x06   // ACR 幅度控制寄存器

#define LSRR_ADD 0x07 // LSR 线性扫描斜率寄存器
#define RDW_ADD 0x08  // RDW 上升扫描增量寄存器
#define FDW_ADD 0x09  // FDW 下降扫描增量寄存器

#define PROFILE_ADDR_BASE 0x0A // Profile寄存器,配置文件寄存器起始地址

// CSR[7:4]通道选择启用位
//#define CH0 0x10
//#define CH1 0x20
//#define CH2 0x40
//#define CH3 0x80
//实验室AD9959板子输出朝上从左往右依次定义为CH0,CH1,CH2,CH3
#define CH0 0x20
#define CH1 0x10
#define CH2 0x80
#define CH3 0x40





// FR1[9:8] 调制电平选择位
#define LEVEL_MOD_2 0x00  // 2电平调制 2阶调制
#define LEVEL_MOD_4 0x01  // 4电平调制 4阶调制
#define LEVEL_MOD_8 0x02  // 8电平调制 8阶调制
#define LEVEL_MOD_16 0x03 // 16电平调制 16阶调制

// CFR[23:22]  幅频相位（AFP）选择位
#define DISABLE_Mod 0x00 // 00  调制已禁用
#define ASK 0x40         // 01  振幅调制，幅移键控
#define FSK 0x80         // 10  频率调制，频移键控
#define PSK 0xc0         // 11  相位调制，相移键控

// （CFR[14]）线性扫描启用 sweep enable
#define SWEEP_ENABLE 0x40  // 1   启用
#define SWEEP_DISABLE 0x00 // 0   不启用

// 外部变量声明
extern uint8_t FR1_DATA[3];
extern uint8_t FR2_DATA[2];
extern double ACC_FRE_FACTOR;
extern uint8_t CFR_DATA[3];

// 函数声明
void AD9959_Delay(uint32_t delay);
void AD9959_Reset(void);
void AD9959_IO_Update(void);
void AD9959_IO_Init(void);
void AD9959_Init(void);

/***********************AD9959基本寄存器操作函数*****************************************/
void AD9959_WriteData(uint8_t RegisterAddress, uint8_t NumberofRegisters, uint8_t *RegisterData);
void Write_CFTW0(uint32_t fre);
void Write_ACR(uint16_t Ampli);
void Write_CPOW0(uint16_t Phase);

void Write_LSRR(uint8_t rsrr, uint8_t fsrr);
void Write_RDW(uint32_t r_delta);
void Write_FDW(uint32_t f_delta);

void Write_Profile_Fre(uint8_t profile, uint32_t data);
void Write_Profile_Ampli(uint8_t profile, uint16_t data);
void Write_Profile_Phase(uint8_t profile, uint16_t data);
/********************************************************************************************/

/*****************************点频操作函数***********************************/
void AD9959_Set_Fre(uint8_t Channel, uint32_t Freq);
void AD9959_Set_Amp(uint8_t Channel, uint16_t Ampli);
void AD9959_Set_Phase(uint8_t Channel, uint16_t Phase);
/****************************************************************************/

/*****************************调制操作函数  ***********************************/
void AD9959_Modulation_Init(uint8_t Channel, uint8_t Modulation, uint8_t Sweep_en, uint8_t Nlevel);
void AD9959_SetFSK(uint8_t Channel, uint32_t *data, uint16_t Phase);
void AD9959_SetASK(uint8_t Channel, uint16_t *data, uint32_t fre, uint16_t Phase);
void AD9959_SetPSK(uint8_t Channel, uint16_t *data, uint32_t Freq);

void AD9959_SetFre_Sweep(uint8_t Channel, uint32_t s_data, uint32_t e_data, uint32_t r_delta, uint32_t f_delta, uint8_t rsrr, uint8_t fsrr, uint16_t Ampli, uint16_t Phase);
void AD9959_SetAmp_Sweep(uint8_t Channel, uint32_t s_Ampli, uint16_t e_Ampli, uint32_t r_delta, uint32_t f_delta, uint8_t rsrr, uint8_t fsrr, uint32_t fre, uint16_t Phase);
void AD9959_SetPhase_Sweep(uint8_t Channel, uint16_t s_data, uint16_t e_data, uint16_t r_delta, uint16_t f_delta, uint8_t rsrr, uint8_t fsrr, uint32_t fre, uint16_t Ampli);
/********************************************************************************************/

#endif

