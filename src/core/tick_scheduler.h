/*
 *  This file is part of CounterStrikeSharp.
 *  CounterStrikeSharp is free software: you can redistribute it and/or modify
 *  it under the terms of the GNU General Public License as published by
 *  the Free Software Foundation, either version 3 of the License, or
 *  (at your option) any later version.
 *
 *  CounterStrikeSharp is distributed in the hope that it will be useful,
 *  but WITHOUT ANY WARRANTY; without even the implied warranty of
 *  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 *  GNU General Public License for more details.
 *
 *  You should have received a copy of the GNU General Public License
 *  along with CounterStrikeSharp.  If not, see <https://www.gnu.org/licenses/>. *
 */

#include <functional>
#include <map>
#include <mutex>
#include <condition_variable>
#include <vector>

namespace counterstrikesharp {
class TickScheduler
{
  public:
    void schedule(int tick, std::function<void()> callback);
    std::vector<std::function<void()>> getCallbacks(int currentTick);

  private:
    // A multimap keeps the insertion order of tasks for the same tick.
    std::multimap<int, std::function<void()>> scheduledTasks;
    std::mutex taskMutex;
};
} // namespace counterstrikesharp
