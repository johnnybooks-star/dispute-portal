// South African formatting for money and dates. Amounts arrive as whole cents and are only turned into rand here, for
// display, so no arithmetic is ever done on fractions.

const rand = new Intl.NumberFormat('en-ZA', { style: 'currency', currency: 'ZAR' })
const shortDate = new Intl.DateTimeFormat('en-ZA', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'Africa/Johannesburg' })
const longDate = new Intl.DateTimeFormat('en-ZA', { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'Africa/Johannesburg' })
const dateTimeFormat = (withYear: boolean) =>
  new Intl.DateTimeFormat('en-ZA', {
    day: 'numeric',
    month: 'short',
    ...(withYear ? { year: 'numeric' } : {}),
    hour: '2-digit',
    minute: '2-digit',
    timeZone: 'Africa/Johannesburg',
  })
const dateTime = dateTimeFormat(false)
const dateTimeWithYear = dateTimeFormat(true)
const yearOnly = new Intl.DateTimeFormat('en-ZA', { year: 'numeric', timeZone: 'Africa/Johannesburg' })

export const money = (cents: number) => rand.format(cents / 100)

/** The disputed amount, saying so when it is only part of the payment: "Disputing R 50,00 of R 299,00". */
export const disputedAmount = (disputed: number, whole: number) =>
  disputed < whole ? `Disputing ${money(disputed)} of ${money(whole)}` : money(disputed)

/** "12 Dec 2026", in South African time. */
export const day = (iso: string) => shortDate.format(new Date(iso))

/** "9 January 2027": used for promises, such as a resolution date, so they can't be misread. */
export const longDay = (iso: string) => longDate.format(new Date(isDateOnly(iso) ? `${iso}T12:00:00+02:00` : iso))

/** "3 Dec, 14:05", with the year added when it isn't this year, so a timeline across New Year reads correctly. */
export const moment = (iso: string) => {
  const date = new Date(iso)
  return (yearOnly.format(date) === yearOnly.format(new Date()) ? dateTime : dateTimeWithYear).format(date)
}

const plainAmount = new Intl.NumberFormat('en-ZA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })

/** An amount the way the form shows it for editing, in the same South African style as every other amount: "1 299,50". */
export const amountText = (cents: number) => plainAmount.format(cents / 100)

/**
 * Cents from what a person typed in rand. Accepts the ways people write it: "299,50", "299.50", "R 1 299,50",
 * "1,299.50" and "1.299,50". The last separator followed by one or two digits is the decimal one; any other
 * separator must group thousands. Null if it is not a valid amount, so nothing is ever misread silently.
 */
export function centsFrom(text: string): number | null {
  const cleaned = text.replace(/[\s\u00a0\u202fR]/g, '')
  const last = Math.max(cleaned.lastIndexOf('.'), cleaned.lastIndexOf(','))
  const hasDecimals = last >= 0 && cleaned.length - last - 1 <= 2
  const whole = hasDecimals ? cleaned.slice(0, last) : cleaned
  const fraction = hasDecimals ? cleaned.slice(last + 1) : ''

  if (!/^(\d+|\d{1,3}([.,]\d{3})+)$/.test(whole) || !/^\d{0,2}$/.test(fraction)) {
    return null
  }

  return Number(whole.replace(/[.,]/g, '')) * 100 + Number(fraction.padEnd(2, '0'))
}

function isDateOnly(value: string) {
  return /^\d{4}-\d{2}-\d{2}$/.test(value)
}

/**
 * Whether the bank is still working on a dispute, so the date it promised to resolve it by still applies. A declined
 * dispute waiting for a possible appeal, or one already resolved, has had its decision: the promise no longer fits.
 */
export function beingWorkedOn(status: string) {
  return ['Submitted', 'InReview', 'PendingApproval', 'AwaitingClientInfo', 'Appealed'].includes(status)
}

/** A file's size the way people say it: 820 KB, 1.4 MB. */
export const fileSize = (bytes: number) =>
  bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / (1024 * 1024)).toFixed(1)} MB`
