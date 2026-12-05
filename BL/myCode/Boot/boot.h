/**
 * @file    boot.h
 * @brief   启动决策与跳转 App
 */
#ifndef BOOT_H
#define BOOT_H

#include <stdbool.h>

/* App 镜像（镜像头 + 向量表）是否有效 */
bool Boot_AppValid(void);

/* 跳转到 App（不返回）；无效镜像时直接返回 */
void Boot_JumpToApp(void);

#endif /* BOOT_H */
