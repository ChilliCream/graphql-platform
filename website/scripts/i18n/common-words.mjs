// English words that need no glossary entry, for the term collection
// (`collect-terms.mjs`). Inflections are covered: `use` stands for `uses`,
// `used` and `using`.

/**
 * Words that carry no meaning of their own. They are never counted, and no
 * phrase is read across one.
 */
export const FUNCTION_WORDS = `
a an the this that these those there here
i you he she it we they me him her us them my your his its our their yours
ours theirs myself yourself itself themselves ourselves one ones
am is are was were be been being isn't aren't wasn't weren't
do does did doing done don't doesn't didn't
have has had having haven't hasn't hadn't
can could may might must shall should will would cannot can't couldn't won't
wouldn't shouldn't let let's
and or but nor so yet if then else than because although though while
whereas unless until since once when whenever where wherever whether
as at by for from in into of off on onto out over per to up upon via with
within without about above across after against along among around before
behind below beneath beside besides between beyond despite down during
except inside near outside through throughout toward towards under
underneath unlike like
who whom whose which what why how
not no none nothing any anything every everything some something each
either neither both all few many much more most less least other others
another such same own several enough
very too also just only even still already again always never often
sometimes usually rather quite instead otherwise however therefore thus
hence now later soon ever
it's that's there's here's what's you're we're they're i'm you'll we'll
they'll it'll you've we've they've i've you'd we'd they'd i'd
e.g i.e etc vs eg ie
`
  .split(/\s+/)
  .filter(Boolean);

/**
 * Words that need no entry: ordinary vocabulary that a translator renders
 * by the sentence, technical words with one obvious rendering (`file`,
 * `user`) and identifiers that prose spells out (`hotchocolate`). The owner
 * of the glossary adds a word here when the term collection lists it and it
 * needs no entry, so that the list keeps showing what is still undecided.
 */
export const ORDINARY_WORDS = `
accepts access actions activity add additional address adopt affect align
allows alongside appear apphost applicable apply approach area array arrives
asks attached attempts authoring auto automatic automatically available
avoid back background based becomes behavior belongs benefits best better
binding block body bound boundaries branch brand breaking brings browser
built business button call caller cancel cancellation canonical capabilities
carries case catalog catches chain changes check choose clean clear clicking
cloud code collect collection combine comes commit common compatibility
compatible complete complex complexity component composite concepts concerns
concrete concurrency conditions conflicts connect consider console constant
construct container contains content continue contributes control coordinate
core correct corresponding count covers create cross current currently
customize data database date day dbcontext decide define definition delay
delete delivered depends depth derived described design details detects
determines developed development differ difference different direct directly
directory disabled discovers discovery display distributed download drop
duplicate easier element emitted empty enabled end enforces ensure enter
entire entirely entry env equivalent error establish estimate evaluated
evolve exact exactly exceeds exclude executable existing expected expensive
experience explicitly explore export express external extract factory fails
failures falls file final find first fit five flow focus folder following
form format forward found full fully functionality further future gate get
give given global globally go good group guarantees hand handles happens
head help hidden hide holds host hotchocolate identify identity image
important improve inc including independent independently individual
inferred information inherits initial initialization inmemory input inspect
install instance interact interactive interactively internal introduced
invalid invoked issues item job keep kind know large last latest layer lead
learn leaves level line links literal lives local locally location lock
logic long longer look made maintain make management manual manually mark
marker match matters maximum means memory minutes missing mo modify module
move multi multipart multiple name native need nested network new next
notification null number object offers old omitted operate optimized
optional order output page parent part participate pass path perform
persisted personal phase picks place please point port position possible pre
prefer prefix present preserve prevents previously prints problem process
produces production profile project protect protocol provides public purpose
push put raise range raw re reach read ready real reason receive recommended
reduce rejected related relationships relevant remain remote remove renamed
repeated replace reports representations represents required requirements
resolution resource restart result resume retrieve returns reuse reviews
right root rows rules run safe save scenarios second section secure security
selected semantic send sent separate serialized serves shape shareable shows
side signal similar simple simply single site size skip slicing small
software solution source specific specify split spreads stable stand
standard start status stays stop storage store string structure supplied
surface switch system table takes target tasks tells template terminal terms
test things three throws time timestamp together top track traffic
transition translates treated tree trigger try tuning turn two typically
underlying understand unified unique update upgrade upload use used useful
user using valid value verify view visit wait walk want watch way web
website well whole wire work worker wraps write written yes zero
`
  .split(/\s+/)
  .filter(Boolean);
