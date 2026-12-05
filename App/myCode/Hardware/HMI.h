#ifndef HMI_H
#define HMI_H
#include "main.h"
#include "string.h"
#include "stdio.h"
#include "uart.h"
#include "g_data.h"
#include <stdarg.h>



typedef struct
{
  char id[10];
} HMI_String_t;

extern HMI_String_t HMI_TXT;

int8_t HMI_SendString(HMI_String_t *HMI_String, char *str);
void HMI_Print(HMI_String_t *HMI_String, const char *format, ...);

int8_t HMI_ReceiveHandle(uint8_t *RxData);
// int8_t HMI_SendInit(void);
// int8_t HMI_SendLength(float Length);
// int8_t HMI_SendLoad(uint8_t Load_Type, float Value);


#endif
