import { twMerge } from "tailwind-merge";

type Props = {
  used: number;
  allowance: number;
  // What is being counted, for example "API requests"
  unit: string;
};

// A monthly allowance as a bar. It turns to the warning colour from 80% and to the
// destructive colour once the allowance is used up, and says so in words as well, since
// colour alone does not carry the state.
export function UsageBar(props: Props) {
  const ratio = props.allowance > 0 ? props.used / props.allowance : 1;
  const percentage = Math.min(Math.round(ratio * 100), 100);
  const exhausted = props.used >= props.allowance;
  const nearLimit = !exhausted && ratio >= 0.8;

  const barColor = exhausted ? "bg-destructive" : nearLimit ? "bg-warning" : "bg-primary";
  const label = `${props.used.toLocaleString()} of ${props.allowance.toLocaleString()} ${props.unit} used this month`;

  return (
    <div className="space-y-1">
      <div className="flex items-baseline justify-between gap-4 text-sm">
        <span>{label}</span>
        <span
          className={twMerge(
            "shrink-0 tabular-nums text-muted-foreground",
            exhausted && "font-medium text-destructive",
            nearLimit && "font-medium text-warning",
          )}
        >
          {exhausted ? "Limit reached" : `${percentage}%`}
        </span>
      </div>
      <div
        role="progressbar"
        aria-label={label}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={percentage}
        aria-valuetext={exhausted ? `${label}. Limit reached.` : `${percentage}%`}
        className="h-2 overflow-hidden rounded bg-accent"
      >
        <div className={twMerge("h-full rounded", barColor)} style={{ width: `${percentage}%` }} />
      </div>
    </div>
  );
}
