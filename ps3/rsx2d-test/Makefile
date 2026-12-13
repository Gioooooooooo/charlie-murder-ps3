#---------------------------------------------------------------------------------
# rsx2d-test - tests for the cmgfx RSX 2D backend (xna/native/rsx)
#   make            -> rsx2d-test.elf, .self, .fake.self (objects in build/)
#   make pkg        -> rsx2d-test.pkg
#
# The cmgfx sources are compiled straight from xna/native/rsx. ps3/build.sh copies only
# ps3/ to the Linux filesystem, so the library directory is searched for in this order:
#   $(CMGFX_DIR), $(CM_REPO)/xna/native/rsx, ../../xna/native/rsx (in-tree build),
#   $(OLDPWD)/xna/native/rsx (build.ps1 run from the repository root: build.sh's cd
#   leaves the repository path in OLDPWD).
# If none is found this program is skipped with a warning, so the other programs build.
#---------------------------------------------------------------------------------
.SUFFIXES:

ifeq ($(strip $(PSL1GHT)),)
$(error "Please set PSL1GHT in your environment. export PSL1GHT=<path>")
endif

include $(PSL1GHT)/ppu_rules

TARGET    := rsx2d-test
BUILD     := build
SOURCES   := source
SHADERS   := shaders
INCLUDES  := include

TITLE     := rsx2d-test - Charlie Murder PS3 port
APPID     := CMRD00002
CONTENTID := UP0001-$(APPID)_00-0000000000000000

ifneq ($(BUILD),$(notdir $(CURDIR)))
CMGFX_CANDIDATES := $(CMGFX_DIR) $(if $(CM_REPO),$(CM_REPO)/xna/native/rsx) \
                    $(CURDIR)/../../xna/native/rsx $(if $(OLDPWD),$(OLDPWD)/xna/native/rsx)
export CMGFX := $(firstword $(foreach d,$(CMGFX_CANDIDATES),$(if $(wildcard $(d)/cmgfx.h),$(abspath $(d)))))
endif

CFLAGS    = -O2 -Wall -std=gnu99 -mcpu=cell $(MACHDEP) $(INCLUDE)
CXXFLAGS  = $(CFLAGS)
LDFLAGS   = $(MACHDEP) -Wl,-Map,$(notdir $@).map

LIBS      := -lrsx -lgcm_sys -lio -lsysutil -lrt -llv2 -lm

ifneq ($(BUILD),$(notdir $(CURDIR)))

export OUTPUT   := $(CURDIR)/$(TARGET)
export VPATH    := $(foreach dir,$(SOURCES),$(CURDIR)/$(dir)) $(foreach dir,$(SHADERS),$(CURDIR)/$(dir)) \
                   $(CMGFX) $(CMGFX)/shaders
export DEPSDIR  := $(CURDIR)/$(BUILD)
export BUILDDIR := $(CURDIR)/$(BUILD)

CFILES   := $(foreach dir,$(SOURCES),$(notdir $(wildcard $(dir)/*.c))) $(notdir $(wildcard $(CMGFX)/*.c))
VCGFILES := $(foreach dir,$(SHADERS),$(notdir $(wildcard $(dir)/*.vcg))) $(notdir $(wildcard $(CMGFX)/shaders/*.vcg))
FCGFILES := $(foreach dir,$(SHADERS),$(notdir $(wildcard $(dir)/*.fcg))) $(notdir $(wildcard $(CMGFX)/shaders/*.fcg))
VPOFILES := $(VCGFILES:.vcg=.vpo)
FPOFILES := $(FCGFILES:.fcg=.fpo)

export LD       := $(CC)
export OFILES   := $(addsuffix .o,$(VPOFILES)) $(addsuffix .o,$(FPOFILES)) $(CFILES:.c=.o)
export INCLUDE  := $(foreach dir,$(INCLUDES),-I$(CURDIR)/$(dir)) -I$(CMGFX) $(LIBPSL1GHT_INC) -I$(CURDIR)/$(BUILD)
export LIBPATHS := $(LIBPSL1GHT_LIB)

.PHONY: $(BUILD) clean pkg

ifeq ($(CMGFX),)
$(BUILD):
	@echo "rsx2d-test: xna/native/rsx not found (set CMGFX_DIR or CM_REPO); skipped"
pkg:
	@echo "rsx2d-test: skipped"
else
$(BUILD):
	@[ -d $@ ] || mkdir -p $@
	@echo "rsx2d-test: cmgfx from $(CMGFX)"
	@$(MAKE) --no-print-directory -C $(BUILD) -f $(CURDIR)/Makefile

pkg: $(BUILD)
	@$(MAKE) --no-print-directory -C $(BUILD) -f $(CURDIR)/Makefile $(OUTPUT).pkg
endif

clean:
	@echo clean ...
	@rm -rf $(BUILD) $(TARGET).elf $(TARGET).self $(TARGET).fake.self $(TARGET).pkg $(TARGET).gnpdrm.pkg

else

DEPENDS := $(OFILES:.o=.d)

$(OUTPUT).self: $(OUTPUT).elf
$(OUTPUT).elf: $(OFILES)

# the C files include the headers bin2o writes next to the shader objects
$(CFILES:.c=.o): $(addsuffix .o,$(VPOFILES)) $(addsuffix .o,$(FPOFILES))

-include $(DEPENDS)

endif
