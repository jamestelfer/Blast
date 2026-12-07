# Licensing

Any part of this implementation that is not covered by the original
notice is Copyright &copy; 2012 James Telfer, and is released under the 
[Apache 2.0 license](http://www.apache.org/licenses/LICENSE-2.0.html).

It should be noted that this algorithm was originally implemented by
PKWare.
 
The C implementation (upon which this is based) is located 
within the [ZLib source tree](https://github.com/madler/zlib/blob/master/contrib/blast/),
with a copy residing as a reference [within](https://github.com/jamestelfer/Blast/blob/master/Blast/reference-code/) this source tree.

See the original [blast.h](https://github.com/madler/zlib/blob/master/contrib/blast/blast.h)
for the terms of the license under which the C implementation was released.

## Implode encoder

The decompressor is a port of `blast.c` to C#, covered by the notice above.
The implode encoder is different: it is not a port.

The implode encoder is a clean-room implementation written solely from
[docs/blast-protocol.md](docs/blast-protocol.md). That specification, including the
match-finding and match-selection algorithm in its encoder guidance, was written from
PKLib's excellent `implode.c` implementation by Ladislav Zezula (part of
[StormLib](https://github.com/ladislav-zezula/StormLib), MIT licence). The encoder was
written without reference to that code, and contains no StormLib code.

This project is very appreciative of the original work and gladly credits Ladislav
Zezula's excellent implementation, without which this encoder would not exist.
