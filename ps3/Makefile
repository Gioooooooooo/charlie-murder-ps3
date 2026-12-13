# Top-level PS3 makefile. Run inside the Linux toolchain environment (see build.sh / build.ps1).
#   make            build every PS3 program
#   make pkg        also build installable .pkg files
#   make clean
SUBDIRS := hello_rsx cil2c-smoke rsx2d-test

.PHONY: all pkg clean $(SUBDIRS)

all: $(SUBDIRS)

$(SUBDIRS):
	$(MAKE) -C $@

pkg:
	for d in $(SUBDIRS); do $(MAKE) -C $$d pkg || exit 1; done

clean:
	for d in $(SUBDIRS); do $(MAKE) -C $$d clean; done
