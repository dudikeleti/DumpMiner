# Practise on a dump

A dump of a crash that you can take apart without waiting for one of your own. The
program is small and made up, and nothing in it is private, so you can also use it
to show DumpMiner to someone else.

Each release has it as one file, for DumpMiner 2.3 or later on Windows or Linux:

**[DumpMiner-practice-dump.zip](https://github.com/dudikeleti/DumpMiner/releases/latest/download/DumpMiner-practice-dump.zip)**
(about 3 MB, 75 MB unpacked). [On a Mac](#on-a-mac), you make the dump yourself, with
the program that is in the file.

It unpacks to a folder, `tea-shop`:

| File | What it is |
|---|---|
| `dump.dmp` | The memory of the process, which .NET 10 wrote on Linux when it crashed |
| `program/` | The program's own files, as they were deployed |
| `labels.json` | The answers, as DumpMiner's tests read them. Leave it closed for now |

## The case

A tea shop runs a program every night, after it has closed, that mails a receipt for
each order of the day. It ran for months. Last night it crashed on one of the orders,
and none after it got a receipt. The log says where, and not what was null or why:

```text
Unhandled exception. System.NullReferenceException: Object reference not set to an instance of an object.
   at TeaShop.ReceiptMailer.Send(Order order) in /_/corpus/TeaShop/NightlyRun.cs:line 33
```

Try to answer each question before you open the answer. The quotes are what DumpMiner
says of this dump; [a check](#how-this-page-is-checked) compares them with a real run.
Addresses, shown here as `0x…`, differ from release to release.

The commands are for the [command-line tool](cli.md), from inside the `tea-shop`
folder. In the [desktop app](#in-the-desktop-app), all of it is on the first page.

## 1. What was null?

```shell
dumpminer analyze dump.dmp --program program
```

`--program` names the folder with the program's files. The dump holds the program's
memory, but not all of its code, and it came from another computer
([Opening dumps](dump-access.md)).

<details>
<summary>Answer</summary>

> Thread 1 ended the process with an unhandled System.NullReferenceException thrown in TeaShop.ReceiptMailer.Send: order.Customer was null.

The statement that crashed has several things that could have been null: the list of
mails, the order, its customer. The exception does not say which one. DumpMiner reads
it from the instruction that failed and the values the dump has:

> **order.Customer** was null in TeaShop.ReceiptMailer.Send, /\_/corpus/TeaShop/NightlyRun.cs:33: the dump still shows it null, and the instruction that failed read its null from there.
>
> The null came from:
>
> - the field TeaShop.Order.Customer of the TeaShop.Order at 0x…

[What was null or zero](analysis-report.md#what-was-null-or-zero) says how it knows, and
when it stays silent.

</details>

## 2. One odd order, or more to come?

If one order was damaged, you can repair it and run the program again. If there are
others, it will crash on the next one. The analysis already has the answer. You can also
ask for it yourself:

```shell
dumpminer query dump.dmp --type TeaShop.Order --where "Customer = null" --group-by Source
```

<details>
<summary>Answer</summary>

There are 26, and they have something in common. The analysis says:

> Of the 4,000 live TeaShop.Order objects, 26 have null in Customer, and Source is the same in all 26 of them, and in none of the others.
>
> | | 26 with null | 3,974 others | The one used |
> |---|---:|---:|---|
> | Source is Marketplace (3) | 26 | 0 | yes |

It says that the two go together, not that one causes the other
([DM0015](rules/DM0015.md)). The query gives the same number from the other side:

> 26 of the 4,000 objects looked at match, 1.4 KiB (1,456 bytes) by themselves.
>
> | Source | Objects | Bytes | One of them |
> | --- | ---: | ---: | --- |
> | Marketplace (3) | 26 | 1,456 | 0x… |

</details>

## 3. Which code left it null?

The crash is in the code that mails receipts, which did nothing wrong but trust the
order. Something made an order without a customer, long before.

```shell
dumpminer usages dump.dmp TeaShop.Order.Customer --program program
```

<details>
<summary>Answer</summary>

Two methods set the customer. A third creates an order and does not:

> Code that sets it:
>
> | Method | At | Stores |
> |---|---|---|
> | TeaShop.WebShop.CheckOut | /\_/corpus/TeaShop/Selling.cs:11 | customer, its parameter |
> | TeaShop.Shop.Take | /\_/corpus/TeaShop/Selling.cs:19 | customer, its parameter |
>
> Code that creates an object and leaves it null:
>
> | Method | At | Creates |
> |---|---|---|
> | TeaShop.Marketplace.Import | /\_/corpus/TeaShop/Selling.cs:34 | TeaShop.Order |

That agrees with what the 26 orders have in common. To see the method as C#, without the
source:

```shell
dumpminer decompile dump.dmp TeaShop.dll!TeaShop.Marketplace --program program
```

> return new Order(number, OrderSource.Marketplace, placed, lines);

The line that it reads from the marketplace has a time, a product, a quantity and a
price that it uses, and one field that it skips. The comment on the class in
[the source](../corpus/TeaShop/Selling.cs) says what is in it.

</details>

## 4. What will crash next?

Suppose you add a check to the mailer, and run the program again tonight. Is that the
end of it?

<details>
<summary>Answer</summary>

No. The analysis found it with the code that leaves the customer null:

> TeaShop.Order.Customer is left null by the code that creates the object in TeaShop.Marketplace.Import. It is also used in 2 other places without a check for null there.

They are in the last table of the command above, after the line that crashed:

> Code that uses it without a check for null in the same method:
>
> | Method | At | Uses |
> |---|---|---|
> | TeaShop.ReceiptMailer.Send | /\_/corpus/TeaShop/NightlyRun.cs:33 | order.Customer, for TeaShop.Customer.Email |
> | TeaShop.Loyalty.AddPoints | /\_/corpus/TeaShop/NightlyRun.cs:40 | order.Customer, for TeaShop.Customer.Points |
> | TeaShop.ParcelLabel.For | /\_/corpus/TeaShop/NightlyRun.cs:48 | order.Customer, for TeaShop.Customer.Address |

Neither method was running, and neither is on a stack: the points are added once a
month, and the label is printed when a parcel is packed. Two more methods use the
customer and check it first, so they are not in the list
([DM0016](rules/DM0016.md)).

</details>

## 5. Does it really crash there?

DumpMiner can run the method that crashed again, in a sandbox, with the order that the
dump has. This works on Windows and Linux.

```shell
dumpminer reproduce dump.dmp --program program
```

<details>
<summary>Answer</summary>

> - Reproduced: yes
>
> | # | Method | IL | Tier | Arguments | Rerun |
> |---|---|---|---|---|---|
> | 0 | TeaShop.ReceiptMailer.Send | 0x50 | quick jitted (unoptimized) | this, order | reproduced |

Once you have a fix, `--fixed` runs the same call on the fixed build, to see that it no
longer throws ([reproduce](cli.md#reproduce-dump)).

</details>

## What to do about it

The dump shows where the customer is missing and why. It does not say what the program
should do then: is an order without a customer allowed? If it is, three methods must
handle it. If it is not, the import must refuse the order, or make a customer from what
the marketplace gives. That is a decision about the shop, and it is yours.

## In the desktop app

Open `dump.dmp`. The app reads the program's files once you choose the `program` folder,
where it says that it lacks them. The report's first page has the verdict, what was null,
the other orders and the code, and each links to what it rests on: the order, the method
that crashed, the 26 orders as a query.

## With an AI agent

With DumpMiner as an [MCP server](mcp.md#setting-up) in your client, ask in your own
words, such as:

```text
Open tea-shop/dump.dmp. Why did it crash, and what else would crash for the same reason?
```

Then compare what it says with the answers here. An agent gets the same analysis, so a
claim that differs from it is the agent's own.

## On a Mac

DumpMiner on a Mac opens only the dumps of a Mac
([Opening dumps](dump-access.md)). Make one with the program in the file. It needs the
[.NET 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0) and crashes in a
second. From inside the `tea-shop` folder:

```shell
mv dump.dmp dump-linux.dmp
DOTNET_DbgEnableMiniDump=1 DOTNET_DbgMiniDumpType=2 DOTNET_DbgMiniDumpName=dump.dmp dotnet program/TeaShop.dll
```

The orders are the same each time. DumpMiner does not run `reproduce` on a Mac, and it
does not read the machine code of Apple silicon yet, so it can leave a question open
there that it answers here. A dump that you make has your own environment variables in
it: do not pass it on.

## How this page is checked

The dump is made anew for each release, by the release's build, from
[the program](../corpus/TeaShop) and its
[labels](../corpus/DumpMiner.PracticeDump/TeaShopProgram.cs), which were written before
DumpMiner first read it. Before a release is published, and every week after,
[a script](../.github/scripts/practice_dump.py) takes the file as you would, on Windows
and on Linux. It fails unless DumpMiner finds every answer and nothing else, and unless
every command on this page says what is quoted under it.

The process gets an environment of its own when it is dumped, and the script refuses to
pack a dump that holds a name, a folder or an environment variable of the computer that
made it.
