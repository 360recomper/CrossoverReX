// This game: costumes chosen on the select screen (src/mkvsdc_costumes.cpp).
#pragma once

#include <cstdint>
#include <string>

#include <rex/ppc/context.h>

void MkvsdcCostumesScreenOpened(bool online);
void MkvsdcCostumesScreenClosed();
void MkvsdcCostumesTick(PPCContext &ctx, uint8_t *base, int player, uint32_t pad, const std::string &fighter);
void MkvsdcCostumesBeforeLoad(PPCContext &ctx, uint8_t *base);
