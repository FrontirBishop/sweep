# Third-party notices

Sweep's own code is under the MIT licence (see LICENSE). It uses no third-party
libraries beyond .NET itself.

## .NET runtime (portable build only)

`Sweep-portable.exe` carries the .NET runtime and Windows Desktop (WPF) runtime inside
the file, so it runs without .NET installed. They are made by the .NET Foundation and
Microsoft and are licensed under the MIT licence:

    The MIT License (MIT)

    Copyright (c) .NET Foundation and Contributors

    Permission is hereby granted, free of charge, to any person obtaining a copy
    of this software and associated documentation files (the "Software"), to deal
    in the Software without restriction, including without limitation the rights
    to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
    copies of the Software, and to permit persons to whom the Software is
    furnished to do so, subject to the following conditions:

    The above copyright notice and this permission notice shall be included in all
    copies or substantial portions of the Software.

    THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
    IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
    FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
    AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
    LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
    OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
    SOFTWARE.

The runtime also contains components under other permissive licences, listed in
the runtime's own THIRD-PARTY-NOTICES file:
https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT and
https://github.com/dotnet/wpf/blob/main/THIRD-PARTY-NOTICES.TXT

## Windows tools Sweep runs

Sweep calls programs that come with Windows: robocopy (copying folders), DISM
(old update components), schtasks (weekly clean), cmd's mklink (junctions) and
winget (updates). If you have the uv Python tool installed, Sweep asks it to clean its
own cache. None of these are distributed with Sweep.
