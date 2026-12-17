/*
 * LWJGL 2 macOS 兼容垫片（Starcloud）。
 *
 * 背景：LWJGL 2.9.2 在 macOS 上会调用 kCGLCESurfaceBackingSize /
 * kCGLCPSurfaceBackingSize 相关的 CGL 接口：
 *   - 窗口模式：CGLDisable(context, kCGLCESurfaceBackingSize)
 *   - 全屏切换：CGLSetParameter(context, kCGLCPSurfaceBackingSize, ...)、
 *              CGLEnable(context, kCGLCESurfaceBackingSize)
 * 在 macOS 26 + OpenGL-on-Metal（QEMU 虚拟 GPU）上，这些调用会令上下文处于
 * kCGLBadDrawable 状态，默认帧缓冲返回 GL_FRAMEBUFFER_UNDEFINED(0x8219)，
 * 导致 Minecraft 1.12.2 在检查帧缓冲时抛 "glCheckFramebufferStatus returned
 * unknown status:33305" 并崩溃。
 *
 * 处理：进程启动时通过 DYLD_INSERT_LIBRARIES 注入本库，用
 * __DATA,__interpose 截住 CGLDisable / CGLEnable / CGLSetParameter：
 *   - SurfaceBackingSize 相关调用变为空操作（默认 backing size 本就跟随视图
 *     尺寸，窗口与全屏都能保持 GL_FRAMEBUFFER_COMPLETE(0x8cd5)）；
 *   - 其余 pname（如 kCGLCPSwapInterval=222 等）按原样转发给系统实现。
 * 转发地址取自 interpose 元组的 replacee 字段（静态初始化）。不能在这里用
 * dlsym：dyld 的 interpose 也会作用到 dlsym 的返回值，拿回的是本垫片自己的
 * 包装函数，会无限递归。
 *
 * 构建（在 macOS 上生成 x86_64 + arm64 通用二进制）：
 *   clang -arch x86_64 -arch arm64 -dynamiclib \
 *     -Wno-deprecated-declarations -framework OpenGL \
 *     -o libstarcloud_lwjgl2_fix.dylib native/macos/lwjgl2_surface_fix.c
 * 产物嵌入 Starcloud.Core（Resources/macos/libstarcloud_lwjgl2_fix.dylib）。
 */
#import <OpenGL/OpenGL.h>
#include <stdio.h>

struct starcloud_interpose_tuple {
    const void *replacement;
    const void *replacee;
};

static CGLError starcloud_cgl_disable(CGLContextObj ctx, CGLContextEnable pname);
static CGLError starcloud_cgl_enable(CGLContextObj ctx, CGLContextEnable pname);
static CGLError starcloud_cgl_set_parameter(CGLContextObj ctx, CGLContextParameter pname, const GLint *params);

/* 必须静态初始化：dyld 在构造函数运行前就会读取 __DATA,__interpose 段。 */
__attribute__((used)) static struct starcloud_interpose_tuple starcloud_interpose_cgl_disable
    __attribute__((section("__DATA,__interpose"))) = {
        (const void *)&starcloud_cgl_disable, (const void *)&CGLDisable };

__attribute__((used)) static struct starcloud_interpose_tuple starcloud_interpose_cgl_enable
    __attribute__((section("__DATA,__interpose"))) = {
        (const void *)&starcloud_cgl_enable, (const void *)&CGLEnable };

__attribute__((used)) static struct starcloud_interpose_tuple starcloud_interpose_cgl_set_parameter
    __attribute__((section("__DATA,__interpose"))) = {
        (const void *)&starcloud_cgl_set_parameter, (const void *)&CGLSetParameter };

static CGLError starcloud_cgl_disable(CGLContextObj ctx, CGLContextEnable pname) {
    if (pname == kCGLCESurfaceBackingSize) {
        fprintf(stderr, "[fixgl] skip CGLDisable(SurfaceBackingSize)\n");
        return kCGLNoError;
    }
    CGLError (*fn)(CGLContextObj, CGLContextEnable) =
        (CGLError (*)(CGLContextObj, CGLContextEnable))starcloud_interpose_cgl_disable.replacee;
    if (fn == NULL || (const void *)fn == (const void *)&starcloud_cgl_disable) {
        return kCGLNoError;
    }
    return fn(ctx, pname);
}

static CGLError starcloud_cgl_enable(CGLContextObj ctx, CGLContextEnable pname) {
    if (pname == kCGLCESurfaceBackingSize) {
        fprintf(stderr, "[fixgl] skip CGLEnable(SurfaceBackingSize)\n");
        return kCGLNoError;
    }
    CGLError (*fn)(CGLContextObj, CGLContextEnable) =
        (CGLError (*)(CGLContextObj, CGLContextEnable))starcloud_interpose_cgl_enable.replacee;
    if (fn == NULL || (const void *)fn == (const void *)&starcloud_cgl_enable) {
        return kCGLNoError;
    }
    return fn(ctx, pname);
}

static CGLError starcloud_cgl_set_parameter(CGLContextObj ctx, CGLContextParameter pname, const GLint *params) {
    if (pname == kCGLCPSurfaceBackingSize) {
        fprintf(stderr, "[fixgl] skip CGLSetParameter(SurfaceBackingSize)\n");
        return kCGLNoError;
    }
    CGLError (*fn)(CGLContextObj, CGLContextParameter, const GLint *) =
        (CGLError (*)(CGLContextObj, CGLContextParameter, const GLint *))starcloud_interpose_cgl_set_parameter.replacee;
    if (fn == NULL || (const void *)fn == (const void *)&starcloud_cgl_set_parameter) {
        return kCGLNoError;
    }
    return fn(ctx, pname, params);
}
