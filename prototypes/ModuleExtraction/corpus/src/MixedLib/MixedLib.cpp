// Mixed-mode (C++/CLI) assembly: native code + managed API.
#include <string.h>
#pragma unmanaged
static int NativeSum(const char* s) { int t = 0; for (size_t i = 0; i < strlen(s); i++) t += s[i]; return t; }
#pragma managed
namespace MixedLib {
    public ref class Api {
    public:
        static System::String^ Hello() { return "MixedLib:" + NativeSum("mixed-mode"); }
    };
}
