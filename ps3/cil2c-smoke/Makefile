#---------------------------------------------------------------------------------
# cil2c-smoke - a C# test program compiled by cil2c (CIL -> C), linked with runtime/,
# built with ppu-gcc for the PS3 PPU. Console output goes to the lv2 TTY.
#   ps3\cil2c-smoke\run.ps1 -Test 02_int_arith   prepares generated/, builds, runs RPCS3, diffs
# generated/ (git-ignored) holds program.c from cil2c and a copy of runtime/. Without it,
# `make` skips this program so the other PS3 programs still build.
#---------------------------------------------------------------------------------
.SUFFIXES:

ifeq ($(strip $(PSL1GHT)),)
$(error "Please set PSL1GHT in your environment. export PSL1GHT=<path>")
endif

include $(PSL1GHT)/ppu_rules

TARGET    := cil2c-smoke
BUILD     := build
SOURCES   := source generated generated/runtime generated/runtime/platform
INCLUDES  := generated/runtime

TITLE     := cil2c smoke test - Charlie Murder PS3 port
APPID     := CMRD00002
CONTENTID := UP0001-$(APPID)_00-0000000000000000

# -fno-strict-aliasing: generated code reads objects through their own C struct and
# through the cil_object / cil_array views of the same memory.
# -ffp-contract=off: no fused multiply-add, so float results are bit-identical to .NET.
CFLAGS    = -O2 -Wall -Wno-unused-label -Wno-unused-variable -Wno-unused-but-set-variable -Wno-unused-function \
            -fno-strict-aliasing -ffp-contract=off -std=gnu99 -mcpu=cell $(MACHDEP) $(INCLUDE)
LDFLAGS   = $(MACHDEP) -Wl,-Map,$(notdir $@).map

LIBS      := -lrt -llv2 -lm

ifneq ($(BUILD),$(notdir $(CURDIR)))

ifeq ($(wildcard $(CURDIR)/generated/program.c),)
.PHONY: all clean pkg
all:
	@echo "cil2c-smoke: no generated/program.c (run ps3/cil2c-smoke/run.ps1); skipped"
pkg: all
clean:
	@rm -rf $(BUILD) $(TARGET).elf $(TARGET).self $(TARGET).fake.self
else
export OUTPUT   := $(CURDIR)/$(TARGET)
export VPATH    := $(foreach dir,$(SOURCES),$(CURDIR)/$(dir))
export DEPSDIR  := $(CURDIR)/$(BUILD)
export BUILDDIR := $(CURDIR)/$(BUILD)

CFILES   := $(foreach dir,$(SOURCES),$(notdir $(wildcard $(dir)/*.c)))

export LD       := $(CC)
export OFILES   := $(CFILES:.c=.o)
export INCLUDE  := $(foreach dir,$(INCLUDES),-I$(CURDIR)/$(dir)) $(LIBPSL1GHT_INC) -I$(CURDIR)/$(BUILD)
export LIBPATHS := $(LIBPSL1GHT_LIB)

.PHONY: $(BUILD) clean pkg

$(BUILD):
	@[ -d $@ ] || mkdir -p $@
	@$(MAKE) --no-print-directory -C $(BUILD) -f $(CURDIR)/Makefile

pkg: $(BUILD)
	@$(MAKE) --no-print-directory -C $(BUILD) -f $(CURDIR)/Makefile $(OUTPUT).pkg

clean:
	@echo clean ...
	@rm -rf $(BUILD) $(TARGET).elf $(TARGET).self $(TARGET).fake.self $(TARGET).pkg $(TARGET).gnpdrm.pkg
endif

else

DEPENDS := $(OFILES:.o=.d)

$(OUTPUT).self: $(OUTPUT).elf
$(OUTPUT).elf: $(OFILES)

-include $(DEPENDS)

endif
