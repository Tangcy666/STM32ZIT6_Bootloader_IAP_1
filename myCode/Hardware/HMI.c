#include "HMI.h"

HMI_String_t HMI_TXT = {"t0"};

int8_t HMI_SendString(HMI_String_t *HMI_String, char *str)
{
  char temp[256];
  sprintf(temp, "%s.txt=\"%s\"\xFF\xFF\xFF", HMI_String->id, str);
  Uart_Send_String(&Uart_HMI, temp);
  return 0;
}

void HMI_Print(HMI_String_t *HMI_String, const char *format, ...)
{
  char message[256];
  va_list args;
  va_start(args, format);
  vsnprintf(message, sizeof(message), format, args);
  va_end(args);

  HMI_SendString(HMI_String, message);
}

// int8_t HMI_SendLength(float Length)
// {
//   char temp[64];
//   sprintf(temp, "%s.txt=\"%.0f cm\"\xFF\xFF\xFF", HMI_Length.id, Length * 100.0f);
//   Uart_Send_String(&Uart_HMI, temp);
//   HMI_SendString(&HMI_Type, HMI_Message_Load[LOAD_TYPE_NONE]);
//   HMI_SendString(&HMI_Value, "----");
//   return 0;
// }

// int8_t HMI_SendLoad(uint8_t Load_Type, float Value)
// {
//   char temp[64];

//   if (Load_Type == LOAD_TYPE_RESISTOR)
//   {
//     HMI_SendString(&HMI_Type, HMI_Message_Load[LOAD_TYPE_RESISTOR]);
//     sprintf(temp, "%s.txt=\"%.2f Ω\"\xFF\xFF\xFF", HMI_Value.id, Value);
//     Uart_Send_String(&Uart_HMI, temp);
//     return 0;
//   }
//   else if (Load_Type == LOAD_TYPE_CAPACITOR)
//   {
//     HMI_SendString(&HMI_Type, HMI_Message_Load[LOAD_TYPE_CAPACITOR]);
//     sprintf(temp, "%s.txt=\"%.1f pF\"\xFF\xFF\xFF", HMI_Value.id, Value);
//     Uart_Send_String(&Uart_HMI, temp);
//     return 0;
//   }
//   else if (Load_Type == LOAD_TYPE_NONE)
//   {
//     HMI_SendString(&HMI_Type, HMI_Message_Load[LOAD_TYPE_NONE]);
//     HMI_SendString(&HMI_Value, "----");
//     return 0;
//   }
//   return 1;
// }

// int8_t HMI_SendInit(void)
// {
//   HMI_SendString(&HMI_Work_State, HMI_Message_Stop);
//   HMI_SendString(&HMI_Length, "---- cm");
//   HMI_SendString(&HMI_Type, HMI_Message_Load[LOAD_TYPE_NONE]);
//   HMI_SendString(&HMI_Value, "----");
//   return 0;
// }

int8_t HMI_ReceiveHandle(uint8_t *RxData)
{
  if (RxData[3] != 0xAA) // 简单指令校验
  {
    return 2;
  }
  if (RxData[1] == 0x00 && RxData[2] == 0x01)
  {
  }
  else if (RxData[1] == 0x00 && RxData[2] == 0x02)
  {
  }
  return 0;
}

//  * @brief 处理接收到的指令
//  * @return 0 成功并修改输出参数结构体, 1 设置范围超出, 2 指令错误
//  */
// uint8_t HMI_ReceiveHandle(uint8_t *RxData, uint8_t Size)
// {
//   if (RxData[6] != 0x00) // 简单指令校验
//   {
//     return 2;
//   }
//   if (RxData[0] == 0x01) // 设置为CW信号
//   {
//     SD_OutParam.SIGType = CW;
//     return 0;
//   }
//   else if (RxData[0] == 0x11) // 设置为AM信号
//   {
//     SD_OutParam.SIGType = AM;
//     return 0;
//   }

//   if (RxData[0] == 0x12) // 载波频率
//   {
//     if (RxData[1] == 0x00)
//     {
//       if (SD_OutParam.CW_Fre <= 30)
//       {
//         return 1;
//       }
//       SD_OutParam.CW_Fre -= 1;
//       printf("n2.val=%d\xFF\xFF\xFF", SD_OutParam.CW_Fre);
//       return 0;
//     }
//     else if (RxData[1] == 0x01)
//     {
//       if (SD_OutParam.CW_Fre >= 40)
//       {
//         return 1;
//       }
//       SD_OutParam.CW_Fre += 1;
//       printf("n2.val=%d\xFF\xFF\xFF", SD_OutParam.CW_Fre);
//       return 0;
//     }
//   }
//   if (RxData[0] == 0x13) // 载波有效值
//   {
//     if (RxData[1] == 0x00)
//     {
//       if (SD_OutParam.CW_RMS <= 10)
//       {
//         return 1;
//       }
//       SD_OutParam.CW_RMS -= 10;
//       printf("n0.val=%d\xFF\xFF\xFF", SD_OutParam.CW_RMS);
//       return 0;
//     }
//     else if (RxData[1] == 0x01)
//     {
//       if (SD_OutParam.CW_RMS >= 1020)
//       {
//         return 1;
//       }
//       SD_OutParam.CW_RMS += 10;
//       printf("n0.val=%d\xFF\xFF\xFF", SD_OutParam.CW_RMS);
//       return 0;
//     }
//     else if (RxData[1] == 0x02)
//     {
//       uint16_t temp1, temp2;
//       uint16_t result;
//       temp1 = RxData[2];
//       temp2 = RxData[3];

//       // sscanf((const char*)RxData, "%*c%*c%d", &result);
//       result = temp2 << 8 | temp1;
//       SD_OutParam.CW_RMS = result;
//       printf("n0.val=%d\xFF\xFF\xFF", SD_OutParam.CW_RMS);
//       return 0;
//     }
//     else if (RxData[1] == 0x03)
//     {
//       uint16_t temp1, temp2;
//       uint16_t result;
//       temp1 = RxData[2];
//       temp2 = RxData[3];
//       result = temp2 << 8 | temp1;
//       SD_OutParam.AM_Mod_RMS = result;
//       printf("n1.val=%d\xFF\xFF\xFF", SD_OutParam.AM_Mod_RMS);
//       return 0;
//     }
//     else if (RxData[1] == 0x04)
//     {
//       uint16_t temp1, temp2;
//       uint16_t result;
//       temp1 = RxData[2];
//       temp2 = RxData[3];
//       result = temp2 << 8 | temp1;
//       SM_OutParam.CW_Phase = result;
//       printf("n3.val=%d\xFF\xFF\xFF", SM_OutParam.CW_Phase);
//       return 0;
//     }
//     else if (RxData[1] == 0x05)
//     {
//       uint16_t temp1, temp2;
//       uint16_t result;
//       temp1 = RxData[2];
//       temp2 = RxData[3];
//       result = temp2 << 8 | temp1;
//       SM_OutParam.AM_Phase = result;
//       printf("n4.val=%d\xFF\xFF\xFF", SM_OutParam.AM_Phase);
//       return 0;
//     }
//   }
//   if (RxData[0] == 0x14) // AM调制度
//   {
//     if (RxData[1] == 0x00)
//     {
//       if (SD_OutParam.AM_Mod_RMS <= 0)
//       {
//         return 1;
//       }
//       SD_OutParam.AM_Mod_RMS -= 10;
//       printf("n1.val=%d\xFF\xFF\xFF", SD_OutParam.AM_Mod_RMS);
//       return 0;
//     }
//     // else if (RxData[1] == 0x01)
//     // {
//     //   if (SD_OutParam.AM_Mod_Depth >= 90)
//     //   {
//     //     return 1;
//     //   }
//     //   SD_OutParam.AM_Mod_Depth += 10;
//     //   printf("n1.val=%d\xFF\xFF\xFF", SD_OutParam.AM_Mod_Depth);
//     //   return 0;
//     // }
//     else if (RxData[1] == 0x01)
//     {
//       if (SD_OutParam.AM_Mod_RMS >= 1020)
//       {
//         return 1;
//       }
//       SD_OutParam.AM_Mod_RMS += 10;
//       printf("n1.val=%d\xFF\xFF\xFF", SD_OutParam.AM_Mod_RMS);
//       return 0;
//     }

//   }
//   if (RxData[0] == 0x21)
//   {
//     if (RxData[1] == 0x00)
//     {
//       if (SM_OutParam.Delay <= 50)
//       {
//         return 1;
//       }
//       SM_OutParam.Delay -= 30;
//       printf("n0.val=%d\xFF\xFF\xFF", SM_OutParam.Delay);
//       return 0;
//     }
//     else if (RxData[1] == 0x01)
//     {
//       if (SM_OutParam.Delay >= 200)
//       {
//         return 1;
//       }
//       SM_OutParam.Delay += 30;
//       printf("n0.val=%d\xFF\xFF\xFF", SM_OutParam.Delay);
//       return 0;
//     }
//   }
//   if (RxData[0] == 0x22)
//   {
//     if (RxData[1] == 0x00)
//     {
//       if (SM_OutParam.Phase <= 0)
//       {
//         return 1;
//       }
//       SM_OutParam.Phase -= 30;
//       printf("n2.val=%d\xFF\xFF\xFF", SM_OutParam.Phase);
//       return 0;
//     }
//     else if (RxData[1] == 0x01)
//     {
//       if (SM_OutParam.Phase >= 180)
//       {
//         return 1;
//       }
//       SM_OutParam.Phase += 30;
//       printf("n2.val=%d\xFF\xFF\xFF", SM_OutParam.Phase);
//       return 0;
//     }
//   }
//   if (RxData[0] == 0x23)
//   {
//     if (RxData[1] == 0x00)
//     {
//       if (SM_OutParam.ATT <= 0)
//       {
//         return 1;
//       }
//       SM_OutParam.ATT -= 1;
//       printf("n1.val=%d\xFF\xFF\xFF", SM_OutParam.ATT);
//       return 0;
//     }
//     else if (RxData[1] == 0x01)
//     {
//       if (SM_OutParam.ATT >= 63)
//       {
//         return 1;
//       }
//       SM_OutParam.ATT += 1;
//       printf("n1.val=%d\xFF\xFF\xFF", SM_OutParam.ATT);
//       return 0;
//     }
//   }
//   if (RxData[0] == 0x00)
//   {
//     SD_OutParam.SIGType = CW;
//     SD_OutParam.CW_Fre = 35;
//     SD_OutParam.CW_RMS = 100;
//     SD_OutParam.AM_Mod_RMS = 100;
//     SD_OutParam.AM_Mod_Depth = 30;
//     SM_OutParam.Delay = 50;
//     SM_OutParam.Phase = 0;
//     SM_OutParam.ATT = 0;
//     return 0;
//   }
//   return 2;
// }
