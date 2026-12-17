import { twMerge } from "tailwind-merge";

type Props = {
  used: number;
  allowance: number;
  // What is being counted, for example "API requests"
  unit: string;
};

// A monthly allowance as a bar. It turns to the warning colour from 80% and to the
// destructive colour once the allowance is used up, and says so in words as well, since
// colour alone does not carry the state. The bar is a native <progress>, styled by
// .usage-bar in styles/index.css.
export function UsageBar(props: Props) {
  const ratio = props.allowance > 0 ? props.used / props.allowance : 1;
  const percentage = Math.min(Math.round(ratio * 100), 100);
  const exhausted = props.used >= props.allowance;
  const nearLimit = !exhausted && ratio >= 0.8;

  const state = exhausted ? "exhausted" : nearLimit ? "warning" : "ok";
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
      <progress
        className="usage-bar"
        data-state={state}
        max={100}
        value={percentage}
        aria-label={label}
        aria-valuetext={exhausted ? `${label}. Limit reached.` : `${percentage}%`}
      />
    </div>
  );
}
