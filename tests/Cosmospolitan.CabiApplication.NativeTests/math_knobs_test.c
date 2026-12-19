/* BSD-3-Clause. Test the actual shared native math and knob implementations. */
#include <assert.h>
#include <stdint.h>
#include <string.h>
extern double floor(double);
extern uint32_t RhGetKnobValues(char ***keys,char ***values);
struct { uint32_t count; const char *entries[4]; } g_compilerEmbeddedKnobsBlob={2,{"first","second","true","false"}};
int main(void) {
    assert(floor(1.75)==1.0 && floor(-1.75)==-2.0);
    assert(floor(0.75)==0.0 && floor(-0.75)==-1.0);
    assert(floor(4503599627370496.0)==4503599627370496.0);
    union { uint64_t bits; double value; } x={UINT64_C(0x8000000000000000)}, y;
    y.value=floor(x.value); assert(y.bits==x.bits);
    x.bits=UINT64_C(0x7ff0000000000000); y.value=floor(x.value); assert(y.bits==x.bits);
    x.bits=UINT64_C(0x7ff8000000000000); y.value=floor(x.value); assert(y.bits==x.bits);
    char **keys=NULL,**values=NULL;
    assert(RhGetKnobValues(&keys,&values)==2);
    assert(!strcmp(keys[0],"first") && !strcmp(keys[1],"second"));
    assert(!strcmp(values[0],"true") && !strcmp(values[1],"false"));
    return 0;
}
