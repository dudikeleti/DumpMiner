# gen191.py <seed> <count> <out> <keys>: gen19, where half of the programs read through a field of a ref struct that is a reference
import os
src = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'gen19.py'), encoding='utf-8').read()
assert src.count('form = R.randrange(44)') == 1
exec(compile(src.replace('form = R.randrange(44)', 'form = 11 if R.random() < .5 else R.randrange(44)'), 'gen19.py', 'exec'))
