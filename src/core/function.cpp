/**
 * =============================================================================
 * Source Python
 * Copyright (C) 2012-2015 Source Python Development Team.  All rights reserved.
 * =============================================================================
 *
 * This program is free software; you can redistribute it and/or modify it under
 * the terms of the GNU General Public License, version 3.0, as published by the
 * Free Software Foundation.
 *
 * This program is distributed in the hope that it will be useful, but WITHOUT
 * ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS
 * FOR A PARTICULAR PURPOSE.  See the GNU General Public License for more
 * details.
 *
 * You should have received a copy of the GNU General Public License along with
 * this program.  If not, see <http://www.gnu.org/licenses/>.
 *
 * As a special exception, the Source Python Team gives you permission
 * to link the code of this program (as well as its derivative works) to
 * "Half-Life 2," the "Source Engine," and any Game MODs that run on software
 * by the Valve Corporation.  You must obey the GNU General Public License in
 * all respects for all other code used.  Additionally, the Source.Python
 * Development Team grants this exception to all derivative works.
 *
 * This file has been modified from its original form, under the terms of GNU
 * General Public License, version 3.0.
 */

#include "core/function.h"

#include <algorithm>

#include "core/log.h"
#include "dyncall/dyncall/dyncall.h"

#include <thread>

namespace counterstrikesharp {

// ============================================================================
// >> GetDynCallConvention
// ============================================================================
int GetDynCallConvention(Convention_t eConv)
{
    switch (eConv)
    {
        case CONV_CUSTOM:
            return -1;
        case CONV_CDECL:
            return DC_CALL_C_DEFAULT;
        case CONV_THISCALL:
#ifdef _WIN32
            return DC_CALL_C_X86_WIN32_THIS_MS;
#else
            return DC_CALL_C_X86_WIN32_THIS_GNU;
#endif
#ifdef _WIN32
        case CONV_STDCALL:
            return DC_CALL_C_X86_WIN32_STD;
        case CONV_FASTCALL:
            return DC_CALL_C_X86_WIN32_FAST_MS;
#endif
    }

    return -1;
}

ValveFunction::ValveFunction(void* ulAddr, Convention_t callingConvention, std::vector<DataType_t> args, DataType_t returnType)
    : m_ulAddr(ulAddr)
{
    m_Args = args;

    m_eReturnType = returnType;

    m_eCallingConvention = callingConvention;

    m_iCallingConvention = GetDynCallConvention(m_eCallingConvention);
}

ValveFunction::ValveFunction(void* ulAddr, Convention_t callingConvention, DataType_t* args, int argCount, DataType_t returnType)
    : m_ulAddr(ulAddr)

{
    m_Args = std::vector<DataType_t>(args, args + argCount);
    m_eReturnType = returnType;

    m_eCallingConvention = callingConvention;
    m_iCallingConvention = GetDynCallConvention(m_eCallingConvention);
}

ValveFunction::~ValveFunction()
{
    m_hook.reset();
    if (m_precallback != nullptr)
    {
        globals::callbackManager.ReleaseCallback(m_precallback);
        m_precallback = nullptr;
    }

    if (m_postcallback != nullptr)
    {
        globals::callbackManager.ReleaseCallback(m_postcallback);
        m_postcallback = nullptr;
    }
}

bool ValveFunction::IsCallable() { return (m_eCallingConvention != CONV_CUSTOM) && (m_iCallingConvention != -1); }

template <class ReturnType, class Function> ReturnType CallHelper(Function func, DCCallVM* vm, void* addr)
{
    ReturnType result;
    result = (ReturnType)func(vm, (void*)addr);
    return result;
}

void CallHelperVoid(DCCallVM* vm, void* addr) { dcCallVoid(vm, (void*)addr); }

void ValveFunction::Call(ScriptContext& script_context, int offset, bool bypass)
{
    if (!IsCallable()) return;

    auto callVM = std::unique_ptr<DCCallVM, decltype(&dcFree)>(dcNewCallVM(4096), dcFree);
    if (!callVM) throw std::bad_alloc();
    auto* g_pCallVM = callVM.get();
    dcReset(g_pCallVM);
    dcMode(g_pCallVM, m_iCallingConvention);

    for (size_t i = 0; i < m_Args.size(); i++)
    {
        int contextIndex = i + offset;
        switch (m_Args[i])
        {
#define ARG(E, T, F, N, D)                                                \
    case DATA_TYPE_##E:                                                   \
        dcArg##D(g_pCallVM, script_context.GetArgument<T>(contextIndex)); \
        break;
            CSSHARP_NUMERIC_DATA_TYPES(ARG)
#undef ARG
            case DATA_TYPE_POINTER:
                dcArgPointer(g_pCallVM, script_context.GetArgument<void*>(contextIndex));
                break;
            case DATA_TYPE_STRING:
                dcArgPointer(g_pCallVM, (void*)script_context.GetArgument<const char*>(contextIndex));
                break;
            default:
                script_context.ThrowNativeError("Unsupported type %i for function parameter %i", (int)m_Args[i], (int)i);
                return;
        }
    }

    void* m_target = m_ulAddr;
    if (bypass)
    {
        m_target = KHook::FindOriginal(m_ulAddr);
    }

    switch (m_eReturnType)
    {
        case DATA_TYPE_VOID:
            CallHelperVoid(g_pCallVM, m_target);
            break;
#define RET(E, T, F, N, D)                                                       \
    case DATA_TYPE_##E:                                                          \
        script_context.SetResult(CallHelper<T>(dcCall##D, g_pCallVM, m_target)); \
        break;
            CSSHARP_SCALAR_DATA_TYPES(RET)
#undef RET
        default:
            script_context.ThrowNativeError("Unsupported function return type %i", (int)m_eReturnType);
            break;
    }
}

KHook::Action ValveFunction::DispatchHook(bool post, DynamicHookContext& hook)
{
    // Managed native access is restricted to the game thread. Do not enter the
    // CLR callback path from an engine worker thread.
    if (globals::gameThreadId != std::this_thread::get_id()) return KHook::Action::Ignore;
    if (post && KHook::WasOriginalFunctionSkipped()) return KHook::Action::Ignore;

    auto* callback = post ? m_postcallback : m_precallback;
    auto nativeCallback = m_callback;
    HookResult result = HookResult::Continue;
    if (nativeCallback) result = (*nativeCallback)(post ? HookMode::Post : HookMode::Pre, hook);

    // Each invocation owns its script context. Nested calls must not reset the
    // outer callback's argument and result buffers.
    auto functions = callback ? callback->GetFunctions() : std::vector<CallbackT>{};
    for (auto function : functions)
    {
        if (result >= HookResult::Stop) break;
        // An earlier handler can remove this one, and then its pointer may already be freed.
        if (!function || !callback->HasListener(function)) continue;
        fxNativeContext raw{};
        ScriptContextRaw context(raw);
        context.Reset();
        context.Push(&hook);
        function(&raw);
        result = (std::max)(result, context.GetResult<HookResult>());
    }
    return result >= HookResult::Handled ? KHook::Action::Supersede : KHook::Action::Ignore;
}

void ValveFunction::EnsureHook()
{
    if (!m_hook)
        m_hook = std::make_unique<DynamicHook>(m_ulAddr, m_Args, m_eReturnType, [this](bool post, DynamicHookContext& hook) {
            return DispatchHook(post, hook);
        });
}

void ValveFunction::AddHook(const std::function<HookResult(HookMode, DynamicHookContext&)>& callback)
{
    EnsureHook();
    m_callback = callback;
}

void ValveFunction::AddHook(CallbackT callable, bool post)
{
    EnsureHook();
    auto*& callback = post ? m_postcallback : m_precallback;
    if (!callback) callback = globals::callbackManager.CreateCallback("");
    callback->AddListener(callable);
}

void ValveFunction::RemoveHook(CallbackT callable, bool post)
{
    auto* callback = post ? m_postcallback : m_precallback;
    if (callback) callback->RemoveListener(callable);
    if ((!m_precallback || !m_precallback->GetFunctionCount()) && (!m_postcallback || !m_postcallback->GetFunctionCount()) && !m_callback)
        m_hook.reset();
}

} // namespace counterstrikesharp
