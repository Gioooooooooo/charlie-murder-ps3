/* PC (OpenGL) version of ps3/rsx2d-test/shaders/rsx2d_fx.fcg for the shared rsx2d test:
   tex0 x vertex colour x tint + overlay (unit 1) x amount. */
#ifndef RSX2D_FX_GLSL_H
#define RSX2D_FX_GLSL_H

static const char rsx2d_fx_glsl[] =
    "#version 120\n"
    "//!unit tex0 0\n"
    "//!unit overlay 1\n"
    "uniform sampler2D tex0;\n"
    "uniform sampler2D overlay;\n"
    "uniform vec4 tint;\n"
    "uniform float amount;\n"
    "varying vec2 v_tex;\n"
    "varying vec4 v_color;\n"
    "void main() {\n"
    "  gl_FragColor = texture2D(tex0, v_tex) * v_color * tint + texture2D(overlay, v_tex) * amount;\n"
    "}\n";

#endif
