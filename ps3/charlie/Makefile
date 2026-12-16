#---------------------------------------------------------------------------------
# charlie - Charlie Murder compiled by cil2c, built with ppu-gcc + PSL1GHT.
#
# Not part of ps3/Makefile's SUBDIRS: it needs the generated game C. ps3/build_game.sh lays
# out a build tree on the Linux filesystem and runs this makefile there:
#   generated/         cil2c --split output: game.h, game_data.c, game_NN.c (derived from the
#                      game: never in the repository)
#   runtime/           copy of runtime/ (+ platform/)
#   xna/               copy of xna/native/*.[ch] and xna/native/monocypher/*.[ch]
#   cmgfx/             copy of xna/native/rsx (+ shaders/)
#   audio/             copy of xna/native/audio (XACT runtime, mixer, libaudio output)
#   source/            this directory's source/ (process parameters)
#---------------------------------------------------------------------------------
.SUFFIXES:

ifeq ($(strip $(PSL1GHT)),)
$(error "Please set PSL1GHT in your environment. export PSL1GHT=<path>")
endif

include $(PSL1GHT)/ppu_rules

TARGET    := charlie
BUILD     := build
SOURCES   := source generated runtime runtime/platform xna cmgfx audio
SHADERS   := cmgfx/shaders
INCLUDES  := runtime xna cmgfx audio

TITLE     := Charlie Murder (cil2c port)
APPID     := CMUR00001
CONTENTID := UP0001-$(APPID)_00-0000000000000000

# GAME_OPT: optimisation of the generated game code (~35 MB of C in ~25 files).
GAME_OPT  ?= -O1
# -fno-strict-aliasing: generated code reads objects through their own C struct and through
# the cil_object / cil_array views of the same memory. -ffp-contract=off: no fused
# multiply-add, so float results are the same as on the PC build and on .NET.
BASEFLAGS = -Wall -Wno-unused-label -Wno-unused-variable -Wno-unused-but-set-variable -Wno-unused-function \
            -Wno-unused-parameter -Wno-missing-braces -fno-strict-aliasing -ffp-contract=off -std=gnu99 \
            -mcpu=cell $(MACHDEP) $(INCLUDE)
CFLAGS    = -O2 $(BASEFLAGS)
LDFLAGS   = $(MACHDEP) -Wl,-Map,$(notdir $@).map

LIBS      := -lrsx -lgcm_sys -lio -lusb -lnet -lsysmodule -lsysutil -laudio -lrt -llv2 -lm

ifneq ($(BUILD),$(notdir $(CURDIR)))

export OUTPUT   := $(CURDIR)/$(TARGET)
export VPATH    := $(foreach dir,$(SOURCES),$(CURDIR)/$(dir)) $(foreach dir,$(SHADERS),$(CURDIR)/$(dir))
export DEPSDIR  := $(CURDIR)/$(BUILD)
export BUILDDIR := $(CURDIR)/$(BUILD)

CFILES   := $(foreach dir,$(SOURCES),$(notdir $(wildcard $(dir)/*.c)))
VCGFILES := $(foreach dir,$(SHADERS),$(notdir $(wildcard $(dir)/*.vcg)))
FCGFILES := $(foreach dir,$(SHADERS),$(notdir $(wildcard $(dir)/*.fcg)))
VPOFILES := $(VCGFILES:.vcg=.vpo)
FPOFILES := $(FCGFILES:.fcg=.fpo)

export LD       := $(CC)
export OFILES   := $(addsuffix .o,$(VPOFILES)) $(addsuffix .o,$(FPOFILES)) $(CFILES:.c=.o)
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

else

DEPENDS := $(OFILES:.o=.d)

$(OUTPUT).self: $(OUTPUT).elf
$(OUTPUT).elf: $(OFILES)

# the generated game: its own optimisation level (compile time and memory)
game_%.o: game_%.c
	@echo "$(notdir $<) ($(GAME_OPT))"
	@$(CC) -MMD -MP -MF $(DEPSDIR)/game_$*.d $(GAME_OPT) $(BASEFLAGS) -c $< -o $@

# cmgfx includes the headers bin2o writes next to the shader objects
$(filter-out game_%.o %.vpo.o %.fpo.o,$(OFILES)): $(filter %.vpo.o %.fpo.o,$(OFILES))

-include $(DEPENDS)

endif
