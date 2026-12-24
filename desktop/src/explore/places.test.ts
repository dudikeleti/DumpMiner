import { describe, expect, it } from 'vitest';
import {
    codePlace,
    describePlace,
    filterOf,
    heapListPlace,
    insidePlace,
    memoryPlace,
    Navigation,
    objectPlace,
    objectsPlace,
    offsetFrom,
    tabStart,
    threadPlace,
    typeCodePlace,
    typeDefinition,
    typePlace,
    whatIfPlace,
    usagesPlace,
} from './places';
import { fullNames } from '../report/format';

describe('Navigation', () => {
    it('starts on the report, with nowhere to go back or forward to', () => {
        const navigation = new Navigation();
        expect(navigation.getSnapshot()).toEqual({ current: { tab: 'report' }, focus: false, back: null, forward: null });
    });

    it('goes back and forward through the places visited, as a browser does', () => {
        const navigation = new Navigation();
        navigation.go(threadPlace(4));
        navigation.go(objectPlace('0x10'));
        expect(navigation.getSnapshot()).toMatchObject({ current: objectPlace('0x10'), back: threadPlace(4), forward: null });

        navigation.back();
        expect(navigation.getSnapshot()).toMatchObject({ current: threadPlace(4), back: { tab: 'report' }, forward: objectPlace('0x10') });
        navigation.back();
        navigation.back();
        expect(navigation.current).toEqual({ tab: 'report' });
        navigation.forward();
        navigation.forward();
        navigation.forward();
        expect(navigation.current).toEqual(objectPlace('0x10'));
    });

    it('forgets the places after the current one when it goes somewhere new', () => {
        const navigation = new Navigation();
        navigation.go(threadPlace(4));
        navigation.go(threadPlace(5));
        navigation.back();
        navigation.go(typePlace('Shop.Cache'));
        expect(navigation.getSnapshot()).toMatchObject({ current: typePlace('Shop.Cache'), back: threadPlace(4), forward: null });
    });

    it('does not count going to the place it is at', () => {
        const navigation = new Navigation();
        navigation.go(threadPlace(4));
        navigation.go(threadPlace(4));
        navigation.back();
        expect(navigation.current).toEqual({ tab: 'report' });
    });

    it('turns a page without a step back to the page before', () => {
        const navigation = new Navigation();
        navigation.go({ tab: 'heap', heap: { kind: 'objects', type: 'Shop.Cache', skip: 0 } });
        navigation.replace({ tab: 'heap', heap: { kind: 'objects', type: 'Shop.Cache', skip: 100 } });
        expect(navigation.getSnapshot()).toMatchObject({ back: { tab: 'report' }, focus: false });
    });

    it('takes focus to the view on a link, back and forward, but not on a tab the user picked', () => {
        const navigation = new Navigation();
        navigation.go(tabStart('heap'), false);
        expect(navigation.getSnapshot().focus).toBe(false);
        navigation.go(objectPlace('0x10'));
        expect(navigation.getSnapshot().focus).toBe(true);
        navigation.go(tabStart('threads'), false);
        navigation.back();
        expect(navigation.getSnapshot().focus).toBe(true);
    });

    it('opens a tab where the user last was in it', () => {
        const navigation = new Navigation();
        expect(navigation.placeInTab('heap')).toEqual({ tab: 'heap', heap: { kind: 'types' } });
        navigation.go(objectPlace('0x10'));
        navigation.go({ tab: 'report' });
        expect(navigation.placeInTab('heap')).toEqual(objectPlace('0x10'));
        expect(navigation.placeInTab('report')).toEqual({ tab: 'report' });
    });

    it('tells its listeners of every move, with a new state each time', () => {
        const navigation = new Navigation();
        const states = [navigation.getSnapshot()];
        navigation.subscribe(() => states.push(navigation.getSnapshot()));
        navigation.go(threadPlace(4));
        navigation.back();
        expect(states).toHaveLength(3);
        expect(new Set(states).size).toBe(3);
    });

    it('keeps the last 200 places', () => {
        const navigation = new Navigation();
        for (let i = 1; i <= 250; i++) {
            navigation.go(threadPlace(i));
        }

        for (let i = 0; i < 300; i++) {
            navigation.back();
        }

        expect(navigation.current).toEqual(threadPlace(51));
    });
});

describe('describePlace', () => {
    it('names where back and forward go', () => {
        expect(describePlace({ tab: 'report' })).toBe('the report');
        expect(describePlace(threadPlace(7))).toBe('thread 7');
        expect(describePlace(tabStart('threads'))).toBe('the threads');
        expect(describePlace(typePlace('Shop.Pricing.PriceWidget'))).toBe('the PriceWidget objects');
        expect(describePlace(typePlace('Shop.Pricing.PriceWidget'), fullNames)).toBe('the Shop.Pricing.PriceWidget objects');
        expect(describePlace(objectPlace('0x7f3a29c0b088'))).toBe('the object at 0x7f3a29c0b088');
        expect(describePlace(whatIfPlace(['root:Shop.Cache.Entries']))).toBe('what a fix would free');
        expect(describePlace({ tab: 'modules', module: 'Shop.dll' })).toBe('module Shop.dll');
        expect(describePlace(memoryPlace('0x7FFD5E3A1F80', 'pointers'))).toBe('the memory at 0x7ffd5e3a1f80');
        expect(describePlace(usagesPlace('Shop.Orders.Order.Customer'))).toBe('the code that uses Order.Customer');
        expect(describePlace(usagesPlace('Shop.dll!Shop.Orders.Order.Customer', 20), fullNames)).toBe('the code that uses Shop.Orders.Order.Customer');
        expect(describePlace(usagesPlace('Shop.dll!0x04000012'))).toBe('the code that uses 0x04000012 of Shop.dll');
        expect(describePlace(usagesPlace('0x7f49ac7f7960'))).toBe('the code that uses the method 0x7f49ac7f7960');
    });
});

describe('usagesPlace', () => {
    it('names a page after the first, and a place in the code its offset, so that going back finds both', () => {
        expect(usagesPlace('Shop.dll!0x04000012')).toEqual({ tab: 'code', target: 'Shop.dll!0x04000012', usages: true });
        expect(usagesPlace('Shop.dll!0x04000012', 20)).toEqual({ tab: 'code', target: 'Shop.dll!0x04000012', usages: true, skip: 20 });
        expect(codePlace('Shop.dll!0x06000021', 0)).toEqual({ tab: 'code', target: 'Shop.dll!0x06000021', at: 0 });
    });
});

describe('typeDefinition', () => {
    it('names a generic type by its arity, as the decompiler does, and gives no definition for an array', () => {
        expect(typeDefinition('Shop.Pricing.PriceWidget')).toBe('Shop.Pricing.PriceWidget');
        expect(typeDefinition('System.Collections.Generic.Dictionary<System.String, System.Collections.Generic.List<System.Int32>>')).toBe(
            'System.Collections.Generic.Dictionary`2',
        );
        expect(typeDefinition('Shop.Cache<System.String>+Entry<Shop.Item>')).toBe('Shop.Cache`1+Entry`1');
        expect(typeDefinition('System.Byte[]')).toBeNull();
        expect(typeDefinition('System.Collections.Generic.List<System.Byte[]>')).toBe('System.Collections.Generic.List`1');
        expect(typeCodePlace('System.String[]')).toBeNull();
        expect(typeCodePlace('Shop.Cache<System.String>')).toEqual({ tab: 'code', target: 'Shop.Cache`1' });
    });

    it('starts each list of the heap at its first page, and names it for back and forward', () => {
        expect(heapListPlace('exceptions')).toEqual({ tab: 'heap', heap: { kind: 'exceptions', skip: 0 } });
        expect(heapListPlace('segments')).toEqual({ tab: 'heap', heap: { kind: 'segments' } });
        expect(describePlace(heapListPlace('finalizer'))).toBe('the finalizer queue');
        expect(describePlace(heapListPlace('handles'))).toBe('the GC handles');
        expect(heapListPlace('strings')).toEqual({ tab: 'heap', heap: { kind: 'strings', skip: 0 } });
        expect(heapListPlace('out-of-memory')).toEqual({ tab: 'heap', heap: { kind: 'out-of-memory' } });
        expect(describePlace(heapListPlace('strings'))).toBe('the duplicate strings');
        expect(describePlace(heapListPlace('sync-blocks'))).toBe('the sync block table');
        expect(describePlace(heapListPlace('heap-check'))).toBe('the check of the heap for corruption');
        expect(describePlace(heapListPlace('out-of-memory'))).toBe('the allocations that failed for lack of memory');
    });

    it("opens an object's memory layout at the byte an address inside it points to", () => {
        expect(insidePlace('0x7f3a29c0b088', 24)).toEqual({
            tab: 'heap',
            heap: { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0, layout: true, at: 24 },
        });
        expect(describePlace(insidePlace('0x7f3a29c0b088', 24))).toBe('the object at 0x7f3a29c0b088');
        expect(offsetFrom('0x7f3a29c0b088', '0x7f3a29c0b0a0')).toBe(24);
        expect(offsetFrom('0x7f3a29c0b088', '0x7f3a29c0b084')).toBe(-4);
        // Addresses past 2^53, as kernel-half or tagged pointers are, still give the exact offset.
        expect(offsetFrom('0xffff800000000001', '0xffff800000000015')).toBe(20);
    });

    it('carries which objects a list counts to the objects of a type, and names them', () => {
        expect(objectsPlace('Shop.Cache', { liveness: 'live', generation: null })).toEqual(typePlace('Shop.Cache'));
        const dead = objectsPlace('System.String', { liveness: 'dead', generation: 'gen2' }, '0x7F3A3A206E18');
        expect(dead).toEqual({
            tab: 'heap',
            heap: { kind: 'objects', type: 'System.String', skip: 0, methodTable: '0x7f3a3a206e18', liveness: 'dead', generation: 'gen2' },
        });
        expect(describePlace(dead)).toBe('the dead string objects of method table 0x7f3a3a206e18 in generation 2');
        expect(describePlace(objectsPlace('Shop.Cache', { liveness: 'all', generation: 'frozen' }))).toBe(
            'the Cache objects in the frozen object heap, live and dead',
        );
        expect(filterOf({ kind: 'objects', type: 'Shop.Cache', skip: 0 })).toEqual({ liveness: 'live', generation: null });
    });
});
