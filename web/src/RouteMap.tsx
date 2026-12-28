export function RouteMap() {
  return <svg viewBox="0 0 460 390" aria-hidden="true">
    <defs>
      <pattern id="blocks" width="100" height="84" patternUnits="userSpaceOnUse" patternTransform="rotate(-25)">
        <path d="M0 0H100V84H0Z M42 0V84 M42 35H100 M0 62H42" stroke="#356062" strokeWidth="2" fill="none"/>
      </pattern>
      <linearGradient id="fade" x2="0" y2="1">
        <stop stopColor="#103e42"/><stop offset="0.5" stopColor="#103e42" stopOpacity="0"/>
      </linearGradient>
    </defs>
    <path fill="url(#blocks)" d="M0 0H460V390H0Z"/>
    <path stroke="#195658" strokeWidth="39" fill="none" d="M-40 62Q95 100 129 235T300 420"/>
    <path stroke="#47706b" strokeWidth="6" fill="none" d="M-10 340L470 116 M120 406L475 240 M340 396L133 -40"/>
    <path fill="url(#fade)" d="M0 0H460V390H0Z"/>
    <path stroke="#bbf279" strokeWidth="6" strokeLinejoin="round" fill="none" d="M72 290L48 240L165 185L202 267L320 212L286 139L368 101"/>
    {[[72,290],[165,185],[320,212]].map(([x,y]) =>
      <circle key={x} cx={x} cy={y} r="9" fill="#103e42" stroke="#eefad6" strokeWidth="5"/>)}
    <path fill="#bbf279" d="M368 104Q342 76 342 61a26 26 0 1 1 52 0Q394 76 368 104"/>
    <circle cx="368" cy="60" r="10" fill="#103e42"/>
  </svg>
}
