/*
 * Copyright (c) 2014 Bas Timmer/NTAuthority et al.
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy
 * of this software and associated documentation files (the "Software"), to deal
 * in the Software without restriction, including without limitation the rights
 * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
 * copies of the Software, and to permit persons to whom the Software is
 * furnished to do so, subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in
 * all copies or substantial portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
 * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
 * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
 * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
 * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
 * THE SOFTWARE.
 *
 * This file has been modified from its original form for use in this program
 * under GNU Lesser General Public License, version 2.
 */

#include "scripting/script_engine.h"

#include <unordered_map>

#include "core/log.h"
#include "core/utils.h"

static std::unordered_map<uint64_t, counterstrikesharp::TNativeHandler> g_registeredHandlers;

namespace counterstrikesharp {

void ScriptContext::ThrowNativeError(const char* msg, ...)
{
    char buff[1024];
    va_list arglist;
    va_start(arglist, msg);
    vsnprintf(buff, sizeof(buff), msg, arglist);
    va_end(arglist);

    // SetResult copies strings into thread-local storage, so buff can go out of scope.
    const char* ptr = buff;
    this->SetResult(ptr);
    *this->m_has_error = 1;
}

void ScriptContext::Reset()
{
    m_numResults = 0;
    m_numArguments = 0;
    *m_has_error = 0;

    for (int i = 0; i < 32; i++)
    {
        m_native_context->arguments[i] = 0;
    }

    m_native_context->result = 0;
}

tl::optional<TNativeHandler> ScriptEngine::GetNativeHandler(uint64_t nativeIdentifier)
{
    auto it = g_registeredHandlers.find(nativeIdentifier);

    if (it != g_registeredHandlers.end())
    {
        return it->second;
    }

    return tl::optional<TNativeHandler>();
}

tl::optional<TNativeHandler> ScriptEngine::GetNativeHandler(std::string identifier)
{
    auto it = g_registeredHandlers.find(hash_string(identifier.c_str()));

    if (it != g_registeredHandlers.end())
    {
        return it->second;
    }

    return tl::optional<TNativeHandler>();
}

bool ScriptEngine::CallNativeHandler(uint64_t nativeIdentifier, ScriptContext& context)
{
    auto h = GetNativeHandler(nativeIdentifier);
    if (h)
    {
        (*h)(context);

        return true;
    }

    return false;
}

void ScriptEngine::RegisterNativeHandlerInt(uint64_t nativeIdentifier, TNativeHandler function)
{
    g_registeredHandlers[nativeIdentifier] = function;
}

void ScriptEngine::InvokeNative(counterstrikesharp::fxNativeContext& context)
{
    if (context.nativeIdentifier == 0) return;

    auto nativeHandler = counterstrikesharp::ScriptEngine::GetNativeHandler(context.nativeIdentifier);

    if (nativeHandler)
    {
        counterstrikesharp::ScriptContextRaw scriptContext(context);

        // A C++ exception that reaches the managed caller ends the process.
        try
        {
            (*nativeHandler)(scriptContext);
        }
        catch (const std::exception& exception)
        {
            scriptContext.ThrowNativeError("%s", exception.what());
        }
    }
    else
    {
        CSSHARP_CORE_WARN("Native Handler was requested but not found: {0:x}", context.nativeIdentifier);

        // Without an error, the managed caller reads the result of the previous native.
        counterstrikesharp::ScriptContextRaw scriptContext(context);
        scriptContext.ThrowNativeError("Native handler was not found: 0x%llX", static_cast<unsigned long long>(context.nativeIdentifier));
    }
}

ScriptContextRaw ScriptEngine::m_context;

} // namespace counterstrikesharp
